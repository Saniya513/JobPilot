using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Controllers;

[ApiController]
[Authorize]
public class FollowUpsController(JobPilotDbContext db, TimeProvider clock) : ControllerBase
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    [HttpGet("api/applications/{applicationId:int}/followups")]
    public async Task<ActionResult<IEnumerable<FollowUpDto>>> ListForApplication(int applicationId)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == applicationId)) return NotFound();
        var items = await db.FollowUps.AsNoTracking().Include(f => f.JobApplication)
            .Where(f => f.JobApplicationId == applicationId).OrderBy(f => f.DueAt).ToListAsync();
        return items.Select(f => FollowUpDto.From(f, Now)).ToList();
    }

    [HttpPost("api/applications/{applicationId:int}/followups")]
    public async Task<ActionResult<FollowUpDto>> Create(int applicationId, CreateFollowUpRequest req)
    {
        var app = await db.Applications.FindAsync(applicationId);
        if (app is null) return NotFound();

        var followUp = new FollowUp { JobApplicationId = applicationId, Title = req.Title.Trim(), Note = req.Note, DueAt = ToUtc(req.DueAt), CreatedAt = Now };
        db.FollowUps.Add(followUp);
        app.UpdatedAt = Now;
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = followUp.Id }, FollowUpDto.From(followUp, Now));
    }

    /// <summary>Open follow-ups that are overdue or due within the next <paramref name="days"/> days, soonest first.</summary>
    [HttpGet("api/followups/upcoming")]
    public async Task<IEnumerable<FollowUpDto>> Upcoming([FromQuery] int days = 7)
    {
        var until = Now.AddDays(Math.Clamp(days, 0, 365));
        var items = await db.FollowUps.AsNoTracking().Include(f => f.JobApplication)
            .Where(f => !f.IsCompleted && f.DueAt <= until).OrderBy(f => f.DueAt).ToListAsync();
        return items.Select(f => FollowUpDto.From(f, Now));
    }

    [HttpGet("api/followups/{id:int}")]
    public async Task<ActionResult<FollowUpDto>> Get(int id)
    {
        var f = await db.FollowUps.AsNoTracking().Include(x => x.JobApplication).FirstOrDefaultAsync(x => x.Id == id);
        return f is null ? NotFound() : FollowUpDto.From(f, Now);
    }

    [HttpPut("api/followups/{id:int}")]
    public async Task<ActionResult<FollowUpDto>> Update(int id, UpdateFollowUpRequest req)
    {
        var f = await db.FollowUps.Include(x => x.JobApplication).FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound();
        f.Title = req.Title.Trim();
        f.Note = req.Note;
        f.DueAt = ToUtc(req.DueAt);
        await db.SaveChangesAsync();
        return FollowUpDto.From(f, Now);
    }

    [HttpPost("api/followups/{id:int}/complete")]
    public async Task<ActionResult<FollowUpDto>> Complete(int id)
    {
        var f = await db.FollowUps.Include(x => x.JobApplication).FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound();
        if (!f.IsCompleted)
        {
            f.IsCompleted = true;
            f.CompletedAt = Now;
            await db.SaveChangesAsync();
        }
        return FollowUpDto.From(f, Now);
    }

    [HttpDelete("api/followups/{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var f = await db.FollowUps.FindAsync(id);
        if (f is null) return NotFound();
        db.FollowUps.Remove(f);
        await db.SaveChangesAsync();
        return NoContent();
    }

    private static DateTime ToUtc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };
}
