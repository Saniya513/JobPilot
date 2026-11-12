namespace JobPilot.Api.Services;

public record MatchAnalysis(
    int Score,
    List<string> MatchedSkills,
    List<string> MissingSkills,
    List<string> Suggestions,
    string Summary,
    string Provider);

/// <summary>Scores how well a resume fits a job description.</summary>
public interface IResumeMatcher
{
    Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default);
}
