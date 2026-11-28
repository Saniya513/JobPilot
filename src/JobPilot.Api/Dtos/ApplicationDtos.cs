using System.ComponentModel.DataAnnotations;
using JobPilot.Api.Models;

namespace JobPilot.Api.Dtos;

public record CreateApplicationRequest(
    [Required, MaxLength(200)] string Company,
    [Required, MaxLength(200)] string Position,
    string? Location,
    [Url] string? JobUrl,
    string? JobDescription,
    decimal? SalaryMin,
    decimal? SalaryMax,
    ApplicationStatus? Status,
    DateTime? AppliedOn,
    string? Notes);

public record UpdateApplicationRequest(
    [Required, MaxLength(200)] string Company,
    [Required, MaxLength(200)] string Position,
    string? Location,
    [Url] string? JobUrl,
    string? JobDescription,
    decimal? SalaryMin,
    decimal? SalaryMax,
    DateTime? AppliedOn,
    string? Notes);

public record ImportJobRequest([Required, MaxLength(2000)] string Url);

public record ChangeStatusRequest([Required] ApplicationStatus Status, string? Note);

public record ApplicationSummary(
    int Id, string Company, string Position, string? Location, ApplicationStatus Status,
    DateTime? AppliedOn, DateTime UpdatedAt, DateTime? NextFollowUpAt, int? BestMatchScore);

public record ApplicationDetail(
    int Id, string Company, string Position, string? Location, string? JobUrl, string? JobDescription,
    decimal? SalaryMin, decimal? SalaryMax, ApplicationStatus Status, DateTime? AppliedOn, string? Notes,
    DateTime CreatedAt, DateTime UpdatedAt,
    IReadOnlyList<StageEventDto> StageHistory, IReadOnlyList<FollowUpDto> FollowUps);

public record StageEventDto(int Id, ApplicationStatus? FromStatus, ApplicationStatus ToStatus, string? Note, DateTime ChangedAt)
{
    public static StageEventDto From(StageEvent s) => new(s.Id, s.FromStatus, s.ToStatus, s.Note, s.ChangedAt);
}

public record PipelineStats(int Total, IReadOnlyDictionary<string, int> ByStatus, double ResponseRate, int OverdueFollowUps, int UpcomingFollowUps);
