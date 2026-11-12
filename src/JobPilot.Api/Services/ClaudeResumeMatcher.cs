using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;

namespace JobPilot.Api.Services;

public class MatchingOptions
{
    public const string Section = "Matching";

    /// <summary>Claude model used for matching.</summary>
    public string Model { get; set; } = "claude-opus-5-5";
}

/// <summary>
/// Uses Claude to read the resume and the posting the way a recruiter would.
/// If the call fails or is declined, it falls back to the keyword matcher so the endpoint still answers.
/// </summary>
public class ClaudeResumeMatcher(AnthropicClient client, MatchingOptions options, ILogger<ClaudeResumeMatcher> logger) : IResumeMatcher
{
    public const string ProviderName = "claude";

    private const string SystemPrompt = """
        You are a technical recruiter helping a job seeker decide how well their resume fits a job posting.
        Judge fit on what the resume shows, not on keywords alone: related experience counts
        (for example, PostgreSQL experience partly covers a MySQL requirement), and skills only listed
        without any evidence count for less. Score from 0 (no fit) to 100 (meets every requirement).
        matchedSkills and missingSkills are short skill names taken from the posting's requirements.
        suggestions are up to 5 concrete edits to the resume for this posting; never suggest claiming
        experience the resume doesn't show. summary is two or three sentences addressed to the job seeker.
        """;

    private static readonly Dictionary<string, JsonElement> Schema = new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            score = new { type = "integer", description = "0 to 100" },
            matchedSkills = new { type = "array", items = new { type = "string" } },
            missingSkills = new { type = "array", items = new { type = "string" } },
            suggestions = new { type = "array", items = new { type = "string" } },
            summary = new { type = "string" },
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "score", "matchedSkills", "missingSkills", "suggestions", "summary" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };

    public async Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default)
    {
        try
        {
            var response = await client.Messages.Create(new MessageCreateParams
            {
                Model = options.Model,
                MaxTokens = 16000,
                System = SystemPrompt,
                OutputConfig = new OutputConfig
                {
                    Effort = Effort.Medium,
                    Format = new JsonOutputFormat { Schema = Schema },
                },
                Messages =
                [
                    new UserMessageParam
                    {
                        Content = $"<job_posting>\n{jobDescription}\n</job_posting>\n\n<resume>\n{resumeText}\n</resume>",
                    },
                ],
            }, ct);

            if (response.StopReason == "refusal")
            {
                logger.LogWarning("Claude declined the match request; using the keyword matcher instead");
                return KeywordResumeMatcher.Analyze(resumeText, jobDescription);
            }

            var json = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
            var parsed = JsonSerializer.Deserialize<ClaudeMatch>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                         ?? throw new JsonException("Empty match response");

            return new MatchAnalysis(
                Math.Clamp(parsed.Score, 0, 100),
                parsed.MatchedSkills ?? new(),
                parsed.MissingSkills ?? new(),
                (parsed.Suggestions ?? new()).Take(5).ToList(),
                parsed.Summary ?? "",
                ProviderName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Claude matching failed; using the keyword matcher instead");
            return KeywordResumeMatcher.Analyze(resumeText, jobDescription);
        }
    }

    private record ClaudeMatch(int Score, List<string>? MatchedSkills, List<string>? MissingSkills, List<string>? Suggestions, string? Summary);
}
