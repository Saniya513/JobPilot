using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace JobPilot.Api.Services;

/// <summary>
/// A local model served by Ollama (https://ollama.com), free and on your own computer.
/// Used for resume matching and cover letters when Ollama:BaseUrl is set and there's no Claude key.
/// With an ApiKey, the same code talks to a hosted OpenAI-compatible API instead (the online demo uses a free OpenRouter model).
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
    /// <summary>
    /// Set for a hosted OpenAI-compatible API, such as https://openrouter.ai/api/v1.
    /// Then requests go to BaseUrl + chat/completions with this key. Empty means Ollama's own /api/chat.
    /// </summary>
    public string ApiKey { get; set; } = "";
    /// <summary>Only sent to OpenAI-compatible APIs, for models that think first: "low" keeps it short.</summary>
    public string ReasoningEffort { get; set; } = "";
    /// <summary>
    /// Comma-separated models to try when the main one is busy or down. Sent as OpenRouter's "models" list, so
    /// OpenRouter moves to the next one itself within the same request. Only used with an ApiKey.
    /// </summary>
    public string FallbackModels { get; set; } = "";

    public string[] ModelList => new[] { Model }
        .Concat(FallbackModels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .Distinct().ToArray();

    public bool OpenAiCompatible => !string.IsNullOrWhiteSpace(ApiKey);
    public bool Enabled => !string.IsNullOrWhiteSpace(BaseUrl);
}

/// <summary>Calls Ollama's /api/chat endpoint (or an OpenAI-compatible chat/completions one) without streaming.</summary>
public class OllamaClient(HttpClient http, OllamaOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string Model => options.Model;
    /// <summary>Shown on the card: "ollama" on your own computer, "hosted-ai" for an online API.</summary>
    public string Provider => options.OpenAiCompatible ? "hosted-ai" : OllamaResumeMatcher.ProviderName;

    /// <param name="format">A JSON schema the answer must follow, or null for plain text.</param>
    public async Task<string> ChatAsync(string system, string user, object? format, CancellationToken ct = default)
    {
        if (options.OpenAiCompatible) return await OpenAiChatAsync(system, user, format, ct);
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

    private async Task<string> OpenAiChatAsync(string system, string user, object? format, CancellationToken ct)
    {
        var request = new
        {
            model = options.Model,
            models = options.ModelList.Length > 1 ? options.ModelList : null,
            temperature = 0.2,
            reasoning_effort = string.IsNullOrWhiteSpace(options.ReasoningEffort) ? null : options.ReasoningEffort,
            response_format = format is null ? null : new { type = "json_schema", json_schema = new { name = "answer", schema = format } },
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(request, options: Json) };
        message.Headers.Authorization = new("Bearer", options.ApiKey);
        using var response = await http.SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"The AI service answered {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }
        var answer = await response.Content.ReadFromJsonAsync<OpenAiResponse>(Json, ct);
        var text = answer?.Choices?.FirstOrDefault()?.Message?.Content?.Trim() ?? "";
        // Some models wrap JSON in a ```json fence even when asked for JSON only.
        return format is null ? text : Regex.Replace(text, @"^```(?:json)?\s*|\s*```$", "");
    }

    private record OpenAiResponse(List<OpenAiChoice>? Choices);
    private record OpenAiChoice(ChatMessage? Message);
    private record ChatResponse(ChatMessage? Message);
    private record ChatMessage(string? Role, string? Content);
}

/// <summary>
/// Asks the local model to judge the fit. Small models are less steady than Claude, so the answer is checked and
/// the keyword matcher is used whenever it's missing or broken. Answers are saved, so the same resume and job
/// are only scored once.
/// </summary>
public partial class OllamaResumeMatcher(OllamaClient ollama, AiResultCache cache, ILogger<OllamaResumeMatcher> logger) : IResumeMatcher
{
    public const string ProviderName = "ollama";

    // The model only checks each requirement; the score is worked out here, so the same findings always give the same
    // score and a missing must-have (like "2+ years of experience") always pulls it down.
    private const string SystemPrompt = """
        You help a job seeker see how well their resume fits a job posting.
        List the posting's requirements (at most 12), starting with each programming language, framework, database
        and tool it names, then years of experience, then other skills. Leave out duties ("analyze applications",
        "conduct testing"): only list what a candidate must have. For each one give:
        - name: a short label of 1 to 4 words, like "Java", "REST APIs", "2+ years experience" or "Communication".
          Never copy a whole sentence from the posting.
        - mustHave: true if the posting says it is required, false if it is a plus, preferred or nice to have.
        - status: "met" if a job, internship or project in the resume shows it, "partial" if the resume only lists it
          or shows something close (PostgreSQL partly covers MySQL), "missing" if the resume doesn't show it.
        Years of experience: add up only the dated jobs and internships in the resume. If that is less than the
        posting asks for, the status is "missing". Courses and school projects don't count as years.
        Soft skills like communication count as "partial" unless the resume gives an example of them.
        suggestions are up to 4 concrete edits to the resume for this posting. Never suggest presenting an internship,
        course or project as more experience than it is, and never suggest claiming anything the resume doesn't show.
        summary is two sentences to the job seeker, honest about any missing must-haves. Answer in JSON only.
        """;

    private static readonly object Schema = new
    {
        type = "object",
        properties = new
        {
            requirements = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        name = new { type = "string" },
                        mustHave = new { type = "boolean" },
                        status = new { type = "string", @enum = new[] { "met", "partial", "missing" } },
                    },
                    required = new[] { "name", "mustHave", "status" },
                },
            },
            suggestions = new { type = "array", items = new { type = "string" } },
            summary = new { type = "string" },
        },
        required = new[] { "requirements", "suggestions", "summary" },
    };

    public async Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default)
    {
        // "v3": results from older versions (model-picked scores, sentence labels) aren't reused.
        var key = AiResultCache.Key("match", "ollama-v3:" + ollama.Model, resumeText, jobDescription);
        if (await cache.GetAsync<MatchAnalysis>(key, ct) is { } saved) return saved;
        try
        {
            var json = await ollama.ChatAsync(SystemPrompt,
                $"<job_posting>\n{jobDescription}\n</job_posting>\n\n<resume>\n{resumeText}\n</resume>", Schema, ct);
            var parsed = JsonSerializer.Deserialize<Answer>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Summary))
                throw new JsonException("The model's answer was missing a summary");
            var requirements = Combine(parsed.Requirements ?? new(), resumeText, jobDescription);
            if (requirements.Count == 0)
                throw new JsonException("No requirements were found");

            var matched = requirements.Where(r => r.Status != "missing").Select(r => r.Name!).Take(12).ToList();
            var missing = requirements.Where(r => r.Status == "missing").OrderByDescending(r => r.MustHave).Select(r => r.Name!).Take(10).ToList();
            var result = new MatchAnalysis(Score(requirements), matched, missing,
                Clean(parsed.Suggestions, 4), parsed.Summary.Trim(), ollama.Provider);
            await cache.SetAsync(key, "match", result, ct);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ollama matching failed; using the keyword matcher instead");
            return KeywordResumeMatcher.Analyze(resumeText, jobDescription);
        }
    }

    /// <summary>
    /// Must-haves weigh twice as much as nice-to-haves; "partial" earns half. Each missing must-have also caps the
    /// score (one caps it at 70, two at 55, three or more at 40), so a posting you can't meet never looks like a strong fit.
    /// </summary>
    public static int Score(IReadOnlyList<Requirement> requirements)
    {
        double earned = 0, possible = 0;
        foreach (var r in requirements)
        {
            var weight = r.MustHave ? 2 : 1;
            possible += weight;
            earned += weight * (r.Status switch { "met" => 1.0, "partial" => 0.5, _ => 0.0 });
        }
        var score = possible == 0 ? 0 : (int)Math.Round(100 * earned / possible);
        var missingMustHaves = requirements.Count(r => r.MustHave && r.Status == "missing");
        var cap = missingMustHaves switch { 0 => 100, 1 => 70, 2 => 55, _ => 40 };
        return Math.Min(score, cap);
    }

    /// <summary>
    /// A small local model often copies whole duty sentences from the posting and skips the actual tech skills.
    /// So the concrete skills come from the skill list (the same one the keyword matcher uses) and are checked against
    /// the resume directly. The model's own items are kept only when they can be given a short label (years of
    /// experience, a soft skill, or a name of up to four words); duty sentences like "Operate with a limited level of
    /// direct supervision" are left out, since they aren't requirements the resume can show.
    /// </summary>
    public static List<Requirement> Combine(List<Requirement> fromModel, string resumeText, string jobDescription)
    {
        var have = SkillCatalog.ExtractWithImplied(resumeText);
        var skills = SkillCatalog.Extract(jobDescription)
            .ToDictionary(k => k, k => new Requirement(k, false, have.Contains(k) ? "met" : "missing"), StringComparer.OrdinalIgnoreCase);

        var others = new List<Requirement>();
        foreach (var r in fromModel.Where(r => !string.IsNullOrWhiteSpace(r.Name)))
        {
            var status = (r.Status ?? "missing").Trim().ToLowerInvariant();
            var mentioned = SkillCatalog.Extract(r.Name!).Where(skills.ContainsKey).ToList();
            if (mentioned.Count > 0 && YearsRegex().IsMatch(r.Name!) is false)
            {
                // The model's item is about skills already on the list: take its must-have flag, and its "partial"
                // when the resume only shows something close (the skill list is exact).
                foreach (var k in mentioned)
                {
                    var sk = skills[k];
                    skills[k] = sk with
                    {
                        MustHave = sk.MustHave || r.MustHave,
                        Status = sk.Status == "missing" && status != "missing" ? "partial" : sk.Status,
                    };
                }
                continue;
            }
            if (Label(r.Name!) is { } label) others.Add(new Requirement(label, r.MustHave, status));
        }

        return skills.Values
            .Concat(others.DistinctBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Take(8))
            .ToList();
    }

    private static readonly (Regex Pattern, string Label)[] SoftSkills =
    [
        (new(@"communicat", RegexOptions.IgnoreCase), "Communication"),
        (new(@"problem[- ]solv", RegexOptions.IgnoreCase), "Problem solving"),
        (new(@"decision[- ]making", RegexOptions.IgnoreCase), "Decision making"),
        (new(@"pressure|deadline", RegexOptions.IgnoreCase), "Working under pressure"),
        (new(@"team ?work|collaborat", RegexOptions.IgnoreCase), "Teamwork"),
        (new(@"independen|self[- ]motivat|self[- ]starter", RegexOptions.IgnoreCase), "Working independently"),
        (new(@"(debugging|troubleshoot)", RegexOptions.IgnoreCase), "Debugging"),
        (new(@"(bachelor|degree|diploma)", RegexOptions.IgnoreCase), "Degree or diploma"),
        (new(@"intermediate[- ]level", RegexOptions.IgnoreCase), "Intermediate-level experience"),
        (new(@"senior[- ]level", RegexOptions.IgnoreCase), "Senior-level experience"),
    ];

    /// <summary>A short label for one of the model's items, or null when it is a duty sentence with no short form.</summary>
    public static string? Label(string name)
    {
        name = Regex.Replace(name.Trim().TrimEnd('.'), @"\s+", " ");
        var years = YearsRegex().Match(name);
        if (years.Success) return $"{years.Groups[1].Value}+ years experience";
        foreach (var (pattern, label) in SoftSkills)
            if (pattern.IsMatch(name)) return label;
        return name.Split(' ').Length <= 4 && name.Length <= 32 ? name : null;
    }

    [GeneratedRegex(@"(\d+)\s*(?:\+|-\s*\d+)?\s*(?:\+\s*)?years?", RegexOptions.IgnoreCase)]
    private static partial Regex YearsRegex();

    private static List<string> Clean(List<string>? items, int max) =>
        (items ?? new()).Select(s => s?.Trim() ?? "").Where(s => s.Length is > 0 and <= 200).Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList();

    public record Requirement(string? Name, bool MustHave, string? Status);

    private record Answer(List<Requirement>? Requirements, List<string>? Suggestions, string? Summary);
}

/// <summary>Asks the local model for a letter that uses only facts from the resume; the template is the fallback.</summary>
public partial class OllamaCoverLetterWriter(OllamaClient ollama, ILogger<OllamaCoverLetterWriter> logger) : ICoverLetterWriter
{
    public const string ProviderName = "ollama";

    private const string SystemPrompt = """
        You write a cover letter for a job seeker. Use ONLY facts written in their resume: real projects, jobs,
        schools and skills from it. Never invent employers, numbers, dates, years of experience or skills.
        If the resume doesn't show something the posting asks for, leave it out.
        Describe each project only with what the resume says about it. Don't add qualities the resume doesn't state,
        such as "secure", "efficient", "scalable" or "robust", and don't claim tasks it doesn't mention, such as
        fixing security issues. When unsure, say less.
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
            return new CoverLetterDraft(text, ollama.Provider);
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
