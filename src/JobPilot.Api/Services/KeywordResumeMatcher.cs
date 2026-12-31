using System.Text.RegularExpressions;

namespace JobPilot.Api.Services;

/// <summary>
/// Offline matcher: finds known skills in the job description and checks which ones the resume mentions.
/// Used when no AI provider is configured, and as the fallback when the AI call fails.
/// </summary>
public partial class KeywordResumeMatcher : IResumeMatcher
{
    public const string ProviderName = "keyword";

    /// <summary>Below this many recognised skills a percentage says little, so the summary says so.</summary>
    public const int FewSkills = 5;

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","and","for","with","you","your","our","are","will","have","has","this","that","from","into","about",
        "experience","work","team","role","job","years","year","able","ability","strong","skills","knowledge",
        "including","such","using","use","must","should","plus","preferred","required","requirements","responsibilities",
        "candidate","position","company","help","build","develop","development","working","new","other","their","they",
        "who","what","which","where","when","all","any","can","not","but","its","per","etc","more","well","good","great",
    };

    public Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default)
        => Task.FromResult(Analyze(resumeText, jobDescription));

    public static MatchAnalysis Analyze(string resumeText, string jobDescription)
    {
        var wanted = SkillCatalog.Extract(jobDescription);
        var have = SkillCatalog.ExtractWithImplied(resumeText);

        int score;
        List<string> matched, missing;
        if (wanted.Count > 0)
        {
            matched = wanted.Where(have.Contains).ToList();
            missing = wanted.Where(s => !have.Contains(s)).ToList();
            score = (int)Math.Round(100.0 * matched.Count / wanted.Count);
        }
        else
        {
            // No known skills in the posting: fall back to plain word overlap.
            var jobWords = Words(jobDescription);
            var resumeWords = Words(resumeText);
            matched = jobWords.Where(resumeWords.Contains).Take(15).ToList();
            missing = jobWords.Where(w => !resumeWords.Contains(w)).Take(15).ToList();
            score = jobWords.Count == 0 ? 0 : (int)Math.Round(100.0 * jobWords.Count(resumeWords.Contains) / jobWords.Count);
        }

        var suggestions = missing.Take(5)
            .Select(s => $"The posting asks for {s}. If you have used it, add a bullet that shows where.")
            .ToList();
        if (suggestions.Count == 0 && wanted.Count > 0)
            suggestions.Add("Your resume covers every skill this posting names. Lead with the ones listed first in the posting.");

        var summary = wanted.Count > 0
            ? $"Your resume mentions {matched.Count} of the {wanted.Count} skills this posting names."
            : "The posting names no skills from the catalog, so this score is based on shared words.";
        if (wanted.Count is > 0 and < FewSkills)
            summary += $" That's only {wanted.Count} skill{(wanted.Count == 1 ? "" : "s")}, so treat the score as a rough guide and read the posting yourself.";

        return new MatchAnalysis(score, matched, missing, suggestions, summary, ProviderName);
    }

    private static HashSet<string> Words(string text) =>
        WordRegex().Matches(text.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(w => w.Length > 2 && !StopWords.Contains(w))
            .ToHashSet();

    [GeneratedRegex("[a-z][a-z+#.]*[a-z+#]")]
    private static partial Regex WordRegex();
}
