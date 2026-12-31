using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace JobPilot.Api.Services;

/// <summary>
/// A local model served by Ollama (https://ollama.com), free and on your own computer.
/// Used for resume matching and cover letters when Ollama:BaseUrl is set and there's no Claude key.
/// </summary>
public class OllamaOptions
{
    public const string Section = "Ollama";

    /// <summary>For example http://localhost:11434, or http://host.docker.internal:11434 from inside Docker.</summary>
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "qwen2.5:7b";
    /// <summary>A 7B model on a laptop CPU can take a minute or more for a cover letter.</summary>
    public int TimeoutSeconds { get; set; } = 300;
    /// <summary>Tokens of context. Resume + posting + answer need about 4,000; Ollama's default is smaller.</summary>
    public int ContextLength { get; set; } = 8192;

    public bool Enabled => !string.IsNullOrWhiteSpace(BaseUrl);
}

/// <summary>Calls Ollama's /api/chat endpoint without streaming.</summary>
public class OllamaClient(HttpClient http, OllamaOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string Model => options.Model;

    /// <param name="format">A JSON schema the answer must follow, or null for plain text.</param>
    public async Task<string> ChatAsync(string system, string user, object? format, CancellationToken ct = default)
    {
        var request = new
        {
            model = options.Model,
            stream = false,
            format,
            options = new { temperature = 0.2, num_ctx = options.ContextLength },
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        using var response = await http.PostAsJsonAsync("api/chat", request, Json, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Ollama answered {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }
        var answer = await response.Content.ReadFromJsonAsync<ChatResponse>(Json, ct);
        return answer?.Message?.Content?.Trim() ?? "";
    }

    private record ChatResponse(ChatMessage? Message);
    private record ChatMessage(string? Role, string? Content);
}

/// <summary>
/// Asks the local model to judge the fit. Small models are less steady than Claude, so the answer is checked and
/// the keyword matcher is used whenever it's missing or broken. Answers are saved, so the same resume and job
/// are only scored once.
/// </summary>
public class OllamaResumeMatcher(OllamaClient ollama, AiResultCache cache, ILogger<OllamaResumeMatcher> logger) : IResumeMatcher
{
    public const string ProviderName = "ollama";

    private const string SystemPrompt = """
        You help a job seeker see how well their resume fits a job posting.
        Read the requirements in the posting, then check the resume for evidence of each one.
        Related experience counts partly (PostgreSQL experience partly covers MySQL). A skill only listed, with no
        project or job that shows it, counts for less. score is 0 (no fit) to 100 (meets every requirement).
        matchedSkills and missingSkills are short skill names from the posting, at most 10 each.
        suggestions are up to 4 concrete resume edits for this posting; never suggest claiming experience the resume
        doesn't show. summary is two sentences to the job seeker. Answer in JSON only.
        """;

    private static readonly object Schema = new
    {
        type = "object",
        properties = new
        {
            score = new { type = "integer" },
            matchedSkills = new { type = "array", items = new { type = "string" } },
            missingSkills = new { type = "array", items = new { type = "string" } },
            suggestions = new { type = "array", items = new { type = "string" } },
            summary = new { type = "string" },
        },
        required = new[] { "score", "matchedSkills", "missingSkills", "suggestions", "summary" },
    };

    public async Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default)
    {
        var key = AiResultCache.Key("match", "ollama:" + ollama.Model, resumeText, jobDescription);
        if (await cache.GetAsync<MatchAnalysis>(key, ct) is { } saved) return saved;
        try
        {
            var json = await ollama.ChatAsync(SystemPrompt,
                $"<job_posting>\n{jobDescription}\n</job_posting>\n\n<resume>\n{resumeText}\n</resume>", Schema, ct);
            var parsed = JsonSerializer.Deserialize<Answer>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var matched = Clean(parsed?.MatchedSkills, 10);
            var missing = Clean(parsed?.MissingSkills, 10);
            if (parsed is null || matched.Count + missing.Count == 0 || string.IsNullOrWhiteSpace(parsed.Summary))
                throw new JsonException("The model's answer was missing skills or a summary");

            var result = new MatchAnalysis(Math.Clamp(parsed.Score, 0, 100), matched, missing,
                Clean(parsed.Suggestions, 4), parsed.Summary.Trim(), ProviderName);
            await cache.SetAsync(key, "match", result, ct);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ollama matching failed; using the keyword matcher instead");
            return KeywordResumeMatcher.Analyze(resumeText, jobDescription);
        }
    }

    private static List<string> Clean(List<string>? items, int max) =>
        (items ?? new()).Select(s => s?.Trim() ?? "").Where(s => s.Length is > 0 and <= 200).Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList();

    private record Answer(int Score, List<string>? MatchedSkills, List<string>? MissingSkills, List<string>? Suggestions, string? Summary);
}

/// <summary>Asks the local model for a letter that uses only facts from the resume; the template is the fallback.</summary>
public partial class OllamaCoverLetterWriter(OllamaClient ollama, ILogger<OllamaCoverLetterWriter> logger) : ICoverLetterWriter
{
    public const string ProviderName = "ollama";

    private const string SystemPrompt = """
        You write a cover letter for a job seeker. Use ONLY facts written in their resume: real projects, jobs,
        schools and skills from it. Never invent employers, numbers, dates, years of experience or skills.
        If the resume doesn't show something the posting asks for, leave it out.
        Write 200 to 300 words in plain text: no Markdown, no headings, no address block, no placeholders.
        Start with "Dear <Company> Hiring Team," then: one short paragraph naming the role and company, two short
        paragraphs that each describe one project or job from the resume and how it fits the posting, and a
        short thank-you. End with "Sincerely," and the applicant's name on the next line.
        """;

    public async Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default)
    {
        var name = string.IsNullOrWhiteSpace(input.ApplicantName) ? "[Your name]" : input.ApplicantName.Trim();
        try
        {
            var text = await ollama.ChatAsync(SystemPrompt, $"""
                Company: {input.Company}
                Role: {input.Position}
                Tone: {input.Tone ?? "professional"}
                Applicant name: {name}

                <job_posting>
                {input.JobDescription}
                </job_posting>

                <resume>
                {input.ResumeText}
                </resume>
                """, null, ct);

            text = MarkdownRegex().Replace(text, "").Trim();
            if (text.Length < 150)
            {
                logger.LogWarning("Ollama returned a letter that was too short; using the template instead");
                return TemplateCoverLetterWriter.Draft(input);
            }
            return new CoverLetterDraft(text, ProviderName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ollama cover letter failed; using the template instead");
            return TemplateCoverLetterWriter.Draft(input);
        }
    }

    // Small models sometimes add **bold** or # headings even when asked not to.
    [GeneratedRegex(@"\*\*|__|^#+\s*", RegexOptions.Multiline)]
    private static partial Regex MarkdownRegex();
}
