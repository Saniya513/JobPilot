namespace JobPilot.Api.Services;

public record MatchAnalysis(
    int Score,
    List<string> MatchedSkills,
    List<string> MissingSkills,
    List<string> Suggestions,
    string Summary,
    string Provider);

public interface IResumeMatcher
{
    Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default);
}
