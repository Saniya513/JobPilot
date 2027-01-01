using System.Text.RegularExpressions;
using System.Text;
using Anthropic;
using Anthropic.Models.Messages;

namespace JobPilot.Api.Services;

public record CoverLetterDraft(string Text, string Provider);

public interface ICoverLetterWriter
{
    Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default);
}

/// <param name="Tone">"professional" (default), "friendly" or "concise".</param>
public record CoverLetterInput(string Company, string Position, string JobDescription, string ResumeText, string? Tone, string? ApplicantName);

/// <summary>
/// Offline writer: a short letter built from the skills the resume and posting share, plus the resume's own lines
/// that show those skills. It never adds anything the resume doesn't say. Used when no AI is set up, and as the
/// fallback when an AI call fails.
/// </summary>
public partial class TemplateCoverLetterWriter : ICoverLetterWriter
{
    public const string ProviderName = "template";

    public Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default) => Task.FromResult(Draft(input));

    public static CoverLetterDraft Draft(CoverLetterInput input)
    {
        var match = KeywordResumeMatcher.Analyze(input.ResumeText, input.JobDescription);
        var skills = match.MatchedSkills.Take(4).ToList();
        var evidence = EvidenceLines(input.ResumeText, skills.Count > 0 ? skills : null, 3);
        var friendly = input.Tone?.Equals("friendly", StringComparison.OrdinalIgnoreCase) == true;
        var concise = input.Tone?.Equals("concise", StringComparison.OrdinalIgnoreCase) == true;

        var sb = new StringBuilder();
        sb.AppendLine($"Dear {input.Company} Hiring Team,");
        sb.AppendLine();
        sb.AppendLine(friendly
            ? $"I was excited to see the {input.Position} position at {input.Company}, and I'd like to apply."
            : $"I am writing to apply for the {input.Position} position at {input.Company}.");

        if (skills.Count > 0)
        {
            var phrases = skills.Select(SkillCatalog.Phrase).ToList();
            sb.AppendLine();
            sb.AppendLine(skills.Count == 1
                ? $"The posting asks for {phrases[0]}, which is something I have practised in my own work."
                : $"The posting asks for {JoinList(phrases)}, and I have practised each of these in my own work.");
        }

        if (evidence.Count > 0 && !concise)
        {
            sb.AppendLine();
            sb.AppendLine(evidence.Count == 1 ? "One example from my resume:" : "A few examples from my resume:");
            foreach (var line in evidence) sb.AppendLine($"• {line}");
        }

        sb.AppendLine();
        sb.AppendLine(friendly
            ? $"I'd love the chance to bring that experience to {input.Company} and learn from your team."
            : $"I would welcome the opportunity to bring this experience to {input.Company} and to grow with your team.");
        sb.AppendLine();
        sb.AppendLine("Thank you for your time and consideration. I look forward to hearing from you.");
        sb.AppendLine();
        sb.AppendLine("Sincerely,");
        sb.Append(string.IsNullOrWhiteSpace(input.ApplicantName) ? "[Your name]" : input.ApplicantName.Trim());
        return new CoverLetterDraft(sb.ToString(), ProviderName);
    }

    /// <summary>
    /// Lines from the resume that read like work done (a bullet or a sentence of a reasonable length), preferring the
    /// ones that mention the given skills. Returned word for word, in resume order.
    /// </summary>
    public static List<string> EvidenceLines(string resume, List<string>? skills, int max)
    {
        var candidates = resume.Split('\n')
            .Select(l => BulletRegex().Replace(l, "").Trim().TrimEnd('.', ';', ','))
            .Select((text, index) => (text, index))
            .Where(c => c.text.Length is >= 30 and <= 220 && c.text.Count(char.IsLetter) > c.text.Length / 2
                        && !c.text.Contains('@') && !c.text.Contains("http", StringComparison.OrdinalIgnoreCase)
                        && c.text.Contains(' ') && !c.text.EndsWith(':') && !IsList(c.text))
            .ToList();

        IEnumerable<(string text, int index)> picked;
        if (skills is { Count: > 0 })
        {
            picked = candidates
                .Select(c => (c, hits: SkillCatalog.ExtractWithImplied(c.text).Count(skills.Contains)))
                .Where(x => x.hits > 0)
                .OrderByDescending(x => x.hits).ThenBy(x => x.c.index)
                .Take(max).Select(x => x.c);
        }
        else picked = candidates.Where(c => ActionVerbRegex().IsMatch(c.text)).Take(max);

        return picked.OrderBy(c => c.index).Select(c => c.text + ".").ToList();
    }

    // "C#, Java, Python, SQL, Git" is a skills list, not an example of work.
    private static bool IsList(string line)
    {
        var parts = line.Split(',', '|', '·');
        return parts.Length >= 4 && parts.Average(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length) <= 2.5;
    }

    private static string JoinList(List<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };

    [GeneratedRegex(@"^\s*(?:[-*•·▪◦‣]|\d+[.)])\s*")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(?:Built|Developed|Designed|Created|Wrote|Implemented|Led|Worked|Improved|Automated|Tested|Deployed|Maintained|Added|Used|Helped|Managed|Integrated|Migrated|Reduced|Delivered|Supported|Collaborated|Analy[sz]ed|Debugged)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ActionVerbRegex();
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
        Describe each project only with what the resume says about it: don't add qualities such as "secure",
        "efficient" or "scalable", or tasks it doesn't mention.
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
