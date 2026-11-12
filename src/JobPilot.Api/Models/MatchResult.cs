namespace JobPilot.Api.Models;

/// <summary>How well a resume fits a job posting, as scored by the matcher.</summary>
public class MatchResult
{
    public int Id { get; set; }
    public int? JobApplicationId { get; set; }
    public JobApplication? JobApplication { get; set; }
    public int? ResumeId { get; set; }
    public Resume? Resume { get; set; }

    /// <summary>0 to 100.</summary>
    public int Score { get; set; }
    public List<string> MatchedSkills { get; set; } = new();
    public List<string> MissingSkills { get; set; } = new();
    public List<string> Suggestions { get; set; } = new();
    public string Summary { get; set; } = "";

    /// <summary>Which matcher produced this: "claude" or "keyword".</summary>
    public string Provider { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
