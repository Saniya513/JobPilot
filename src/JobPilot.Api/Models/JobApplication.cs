namespace JobPilot.Api.Models;

public class JobApplication
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public required string Company { get; set; }
    public required string Position { get; set; }
    public string? Location { get; set; }
    public string? JobUrl { get; set; }
    public string? JobDescription { get; set; }
    public decimal? SalaryMin { get; set; }
    public decimal? SalaryMax { get; set; }
    public ApplicationStatus Status { get; set; } = ApplicationStatus.Saved;
    public DateTime? AppliedOn { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<StageEvent> StageHistory { get; set; } = new();
    public List<FollowUp> FollowUps { get; set; } = new();
    public List<MatchResult> Matches { get; set; } = new();
    public List<CoverLetter> CoverLetters { get; set; } = new();
}
