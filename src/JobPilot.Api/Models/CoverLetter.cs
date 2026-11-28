namespace JobPilot.Api.Models;

/// <summary>A saved cover letter draft for one application. The text can be edited after it's generated.</summary>
public class CoverLetter
{
    public int Id { get; set; }
    public int JobApplicationId { get; set; }
    public JobApplication? JobApplication { get; set; }
    public int? ResumeId { get; set; }
    public Resume? Resume { get; set; }
    public string Tone { get; set; } = "professional";
    public required string Text { get; set; }

    /// <summary>Who wrote the first draft: "claude" or "template".</summary>
    public string Provider { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
