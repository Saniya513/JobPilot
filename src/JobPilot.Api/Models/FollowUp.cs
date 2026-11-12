namespace JobPilot.Api.Models;

/// <summary>A reminder to do something about an application, e.g. email the recruiter.</summary>
public class FollowUp
{
    public int Id { get; set; }
    public int JobApplicationId { get; set; }
    public JobApplication? JobApplication { get; set; }
    public required string Title { get; set; }
    public string? Note { get; set; }
    public DateTime DueAt { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
