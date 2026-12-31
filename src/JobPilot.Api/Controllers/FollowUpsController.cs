using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Controllers;

[ApiController]
[Authorize]
public class FollowUpsController(JobPilotDbContext db, TimeProvider clock, UserToday today) : ControllerBase
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    [HttpGet("api/applications/{applicationId:int}/followups")]
    public async Task<ActionResult<IEnumerable<FollowUpDto>>> ListForApplication(int applicationId)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == applicationId)) return NotFound();
        var items = await db.FollowUps.AsNoTracking().Include(f => f.JobApplication)
            .Where(f => f.JobApplicationId == applicationId).OrderBy(f => f.DueAt).ToListAsync();
        return items.Select(f => FollowUpDto.From(f, today.Date)).ToList();
    }

    [HttpPost("api/applications/{applicationId:int}/followups")]
    public async Task<ActionResult<FollowUpDto>> Create(int applicationId, CreateFollowUpRequest req)
    {
        var app = await db.Applications.FindAsync(applicationId);
        if (app is null) return NotFound();

        var followUp = new FollowUp { JobApplicationId = applicationId, Title = req.Title.Trim(), Note = req.Note, DueAt = UserToday.DueDate(req.DueAt), CreatedAt = Now };
        db.FollowUps.Add(followUp);
        app.UpdatedAt = Now;
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = followUp.Id }, FollowUpDto.From(followUp, today.Date));
    }

    /// <summary>Open follow-ups that are overdue or due within the next <paramref name="days"/> days, soonest first.</summary>
    [HttpGet("api/followups/upcoming")]
    public async Task<IEnumerable<FollowUpDto>> Upcoming([FromQuery] int days = 7)
    {
        var until = today.Date.AddDays(Math.Clamp(days, 0, 365) + 1); // through the end of the last day
        var items = await db.FollowUps.AsNoTracking().Include(f => f.JobApplication)
            .Where(f => !f.IsCompleted && f.DueAt < until).OrderBy(f => f.DueAt).ToListAsync();
        return items.Select(f => FollowUpDto.From(f, today.Date));
    }

    [HttpGet("api/followups/{id:int}")]
    public async Task<ActionResult<FollowUpDto>> Get(int id)
    {
        var f = await db.FollowUps.AsNoTracking().Include(x => x.JobApplication).FirstOrDefaultAsync(x => x.Id == id);
        return f is null ? NotFound() : FollowUpDto.From(f, today.Date);
    }

    [HttpPut("api/followups/{id:int}")]
    public async Task<ActionResult<FollowUpDto>> Update(int id, UpdateFollowUpRequest req)
    {
        var f = await db.FollowUps.Include(x => x.JobApplication).FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound();
        f.Title = req.Title.Trim();
        f.Note = req.Note;
        f.DueAt = UserToday.DueDate(req.DueAt);
        await db.SaveChangesAsync();
        return FollowUpDto.From(f, today.Date);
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
        return FollowUpDto.From(f, today.Date);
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

}
