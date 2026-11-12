using System.ComponentModel.DataAnnotations;
using JobPilot.Api.Models;

namespace JobPilot.Api.Dtos;

public record CreateFollowUpRequest([Required, MaxLength(200)] string Title, string? Note, [Required] DateTime DueAt);

public record UpdateFollowUpRequest([Required, MaxLength(200)] string Title, string? Note, [Required] DateTime DueAt);

public record FollowUpDto(int Id, int ApplicationId, string? Company, string? Position, string Title, string? Note,
    DateTime DueAt, bool IsCompleted, DateTime? CompletedAt, bool IsOverdue)
{
    public static FollowUpDto From(FollowUp f, DateTime now) => new(
        f.Id, f.JobApplicationId, f.JobApplication?.Company, f.JobApplication?.Position, f.Title, f.Note,
        f.DueAt, f.IsCompleted, f.CompletedAt, !f.IsCompleted && f.DueAt < now);
}
