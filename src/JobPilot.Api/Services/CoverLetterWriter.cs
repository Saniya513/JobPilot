using System.Text;
using Anthropic;
using Anthropic.Models.Messages;

namespace JobPilot.Api.Services;

public record CoverLetterDraft(string Text, string Provider);

/// <summary>Drafts a cover letter for one application from one resume.</summary>
public interface ICoverLetterWriter
{
    Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default);
}

/// <param name="Tone">"professional" (default), "friendly" or "concise".</param>
public record CoverLetterInput(string Company, string Position, string JobDescription, string ResumeText, string? Tone, string? ApplicantName);

/// <summary>
/// Offline writer: fills a short template with the skills the resume and posting have in common.
/// Used when no API key is set, and as the fallback when the Claude call fails.
/// </summary>
public class TemplateCoverLetterWriter : ICoverLetterWriter
{
    public const string ProviderName = "template";

    public Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default) => Task.FromResult(Draft(input));

    public static CoverLetterDraft Draft(CoverLetterInput input)
    {
        var match = KeywordResumeMatcher.Analyze(input.ResumeText, input.JobDescription);
        var skills = match.MatchedSkills.Take(4).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"Dear {input.Company} Hiring Team,");
        sb.AppendLine();
        sb.AppendLine($"I am writing to apply for the {input.Position} position at {input.Company}.");
        if (skills.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"The role calls for {JoinList(skills)}, and these are skills I have used in my own work. " +
                          "My resume gives the details of the projects where I applied them.");
        }
        sb.AppendLine();
        sb.AppendLine(input.Tone?.ToLowerInvariant() switch
        {
            "friendly" => $"I'd love the chance to bring that experience to {input.Company} and learn from your team.",
            "concise" => $"I would welcome the chance to contribute at {input.Company}.",
            _ => $"I would welcome the opportunity to contribute these skills at {input.Company} and to grow with your team.",
        });
        sb.AppendLine();
        sb.AppendLine("Thank you for your time and consideration. I look forward to hearing from you.");
        sb.AppendLine();
        sb.AppendLine("Sincerely,");
        sb.Append(string.IsNullOrWhiteSpace(input.ApplicantName) ? "[Your name]" : input.ApplicantName.Trim());
        return new CoverLetterDraft(sb.ToString(), ProviderName);
    }

    private static string JoinList(List<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + ", and " + items[^1],
    };
}

/// <summary>Asks Claude to write a tailored cover letter grounded only in what the resume shows.</summary>
public class ClaudeCoverLetterWriter(AnthropicClient client, MatchingOptions options, ILogger<ClaudeCoverLetterWriter> logger) : ICoverLetterWriter
{
    public const string ProviderName = "claude";

    private const string SystemPrompt = """
        You write cover letters for job seekers. Write one letter, 250 to 350 words, in plain text with no
        Markdown and no placeholders other than the applicant's name if it is not given.
        Ground every claim in the resume: name specific projects or experience from it that fit the posting's
        requirements, and never invent experience, employers, numbers or skills the resume does not show.
        Open with the role and company, give two short paragraphs of evidence, and close with a brief thank you.
        Reply with the letter only.
        """;

    public async Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default)
    {
        try
        {
            var response = await client.Messages.Create(new MessageCreateParams
            {
                Model = options.Model,
                MaxTokens = 4000,
                System = SystemPrompt,
                OutputConfig = new OutputConfig { Effort = Effort.Medium },
                Messages =
                [
                    new UserMessageParam
                    {
                        Content = $"""
                            Company: {input.Company}
                            Role: {input.Position}
                            Tone: {input.Tone ?? "professional"}
                            Applicant name: {input.ApplicantName ?? "(not given)"}

                            <job_posting>
                            {input.JobDescription}
                            </job_posting>

                            <resume>
                            {input.ResumeText}
                            </resume>
                            """,
                    },
                ],
            }, ct);

            var text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text)).Trim();
            if (response.StopReason == "refusal" || text.Length == 0)
            {
                logger.LogWarning("Claude returned no cover letter; using the template instead");
                return TemplateCoverLetterWriter.Draft(input);
            }
            return new CoverLetterDraft(text, ProviderName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Claude cover letter failed; using the template instead");
            return TemplateCoverLetterWriter.Draft(input);
        }
    }
}
