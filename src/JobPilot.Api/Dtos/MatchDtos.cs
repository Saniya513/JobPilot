using System.ComponentModel.DataAnnotations;
using JobPilot.Api.Models;

namespace JobPilot.Api.Dtos;

public record CreateResumeRequest([Required, MaxLength(200)] string Name, [Required] string Content);

public record ResumeDto(int Id, string Name, string Content, DateTime CreatedAt)
{
    public static ResumeDto From(Resume r) => new(r.Id, r.Name, r.Content, r.CreatedAt);
}

/// <summary>Score a stored resume against a stored application's job description.</summary>
public record MatchApplicationRequest([Required] int ResumeId);

/// <summary>Score any resume text against any job description, without saving either.</summary>
public record QuickMatchRequest([Required] string ResumeText, [Required] string JobDescription);

public record MatchResultDto(int Id, int? ApplicationId, int? ResumeId, int Score,
    IReadOnlyList<string> MatchedSkills, IReadOnlyList<string> MissingSkills, IReadOnlyList<string> Suggestions,
    string Summary, string Provider, DateTime CreatedAt)
{
    public static MatchResultDto From(MatchResult m) => new(m.Id, m.JobApplicationId, m.ResumeId, m.Score,
        m.MatchedSkills, m.MissingSkills, m.Suggestions, m.Summary, m.Provider, m.CreatedAt);
}

/// <summary>Draft a cover letter for this application from a saved resume.</summary>
/// <param name="Tone">"professional" (default), "friendly" or "concise".</param>
public record CoverLetterRequest([Required] int ResumeId, [RegularExpression("(?i)professional|friendly|concise")] string? Tone, [MaxLength(200)] string? ApplicantName);

public record UpdateCoverLetterRequest([Required, MaxLength(20000)] string Text);

public record CoverLetterDto(int Id, int ApplicationId, int? ResumeId, string Tone, string Text, string Provider, DateTime CreatedAt, DateTime UpdatedAt)
{
    public static CoverLetterDto From(CoverLetter c) => new(c.Id, c.JobApplicationId, c.ResumeId, c.Tone, c.Text, c.Provider, c.CreatedAt, c.UpdatedAt);
}
