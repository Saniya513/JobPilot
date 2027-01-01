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
[Route("api/applications")]
public class ApplicationsController(JobPilotDbContext db, ICurrentUser currentUser, TimeProvider clock, UserToday today) : ControllerBase
{
    /// <summary>List applications, optionally filtered by stage or a search term.</summary>
    [HttpGet]
    public async Task<IEnumerable<ApplicationSummary>> List([FromQuery] ApplicationStatus? status, [FromQuery] string? search)
    {
        var query = db.Applications.AsNoTracking();
        if (status is not null) query = query.Where(a => a.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(a => a.Company.ToLower().Contains(term) || a.Position.ToLower().Contains(term));
        }

        var rows = await query
            .Select(a => new
            {
                a.Id, a.Company, a.Position, a.Location, a.Status, a.AppliedOn, a.UpdatedAt,
                NextFollowUpAt = a.FollowUps.Where(f => !f.IsCompleted).OrderBy(f => f.DueAt).Select(f => (DateTime?)f.DueAt).FirstOrDefault(),
                // The best of each resume's latest score, so an old result doesn't outrank a newer one.
                BestMatchScore = a.Matches
                    .Where(m => !a.Matches.Any(n => n.ResumeId == m.ResumeId && n.Id > m.Id))
                    .Max(m => (int?)m.Score),
            })
            .ToListAsync();

        return rows
            .OrderByDescending(a => a.UpdatedAt)
            .Select(a => new ApplicationSummary(a.Id, a.Company, a.Position, a.Location, a.Status, a.AppliedOn, a.UpdatedAt, a.NextFollowUpAt, a.BestMatchScore));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ApplicationDetail>> Get(int id)
    {
        var app = await db.Applications.AsNoTracking()
            .Include(a => a.StageHistory)
            .Include(a => a.FollowUps)
            .FirstOrDefaultAsync(a => a.Id == id);
        return app is null ? NotFound() : ToDetail(app);
    }

    [HttpPost]
    public async Task<ActionResult<ApplicationDetail>> Create(CreateApplicationRequest req)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var status = req.Status ?? ApplicationStatus.Saved;
        var app = new JobApplication
        {
            UserId = currentUser.UserId!.Value,
            Company = req.Company.Trim(),
            Position = req.Position.Trim(),
            Location = req.Location,
            JobUrl = req.JobUrl,
            JobDescription = req.JobDescription,
            SalaryMin = req.SalaryMin,
            SalaryMax = req.SalaryMax,
            Status = status,
            AppliedOn = req.AppliedOn ?? (status >= ApplicationStatus.Applied ? now : null),
            Notes = req.Notes,
            CreatedAt = now,
            UpdatedAt = now,
        };
        app.StageHistory.Add(new StageEvent { FromStatus = null, ToStatus = status, ChangedAt = now, Note = "Created" });

        db.Applications.Add(app);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = app.Id }, ToDetail(app));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ApplicationDetail>> Update(int id, UpdateApplicationRequest req)
    {
        var app = await db.Applications.Include(a => a.StageHistory).Include(a => a.FollowUps).FirstOrDefaultAsync(a => a.Id == id);
        if (app is null) return NotFound();

        app.Company = req.Company.Trim();
        app.Position = req.Position.Trim();
        app.Location = req.Location;
        app.JobUrl = req.JobUrl;
        app.JobDescription = req.JobDescription;
        app.SalaryMin = req.SalaryMin;
        app.SalaryMax = req.SalaryMax;
        app.AppliedOn = req.AppliedOn;
        app.Notes = req.Notes;
        app.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();
        return ToDetail(app);
    }

    /// <summary>Move an application to a new stage. The move is recorded in its stage history.</summary>
    [HttpPatch("{id:int}/status")]
    public async Task<ActionResult<ApplicationDetail>> ChangeStatus(int id, ChangeStatusRequest req)
    {
        var app = await db.Applications.Include(a => a.StageHistory).Include(a => a.FollowUps).FirstOrDefaultAsync(a => a.Id == id);
        if (app is null) return NotFound();
        if (app.Status == req.Status) return ToDetail(app);

        var now = clock.GetUtcNow().UtcDateTime;
        app.StageHistory.Add(new StageEvent { FromStatus = app.Status, ToStatus = req.Status, Note = req.Note, ChangedAt = now });
        app.Status = req.Status;
        if (req.Status >= ApplicationStatus.Applied && app.AppliedOn is null) app.AppliedOn = now;
        app.UpdatedAt = now;
        await db.SaveChangesAsync();
        return ToDetail(app);
    }

    /// <summary>
    /// Read a job posting page and return its details (company, role, location, description, salary) to review
    /// before saving with POST /api/applications. Nothing is saved.
    /// </summary>
    [HttpPost("import")]
    public async Task<ActionResult<ImportedJob>> Import(ImportJobRequest req, [FromServices] JobImporter importer, CancellationToken ct)
    {
        try
        {
            var job = await importer.ImportAsync(req.Url.Trim(), ct);
            if (job.Position is null && job.Company is null && job.JobDescription is null)
                return UnprocessableEntity(new ProblemDetails { Title = "No job details were found on that page. Paste the description instead.", Status = 422 });
            return job with { Company = Truncate(job.Company, 200), Position = Truncate(job.Position, 200) };
        }
        catch (JobImportException ex)
        {
            return UnprocessableEntity(new ProblemDetails { Title = ex.Message, Status = 422 });
        }
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    [HttpGet("{id:int}/history")]
    public async Task<ActionResult<IEnumerable<StageEventDto>>> History(int id)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == id)) return NotFound();
        var events = await db.StageEvents.AsNoTracking().Where(s => s.JobApplicationId == id).OrderBy(s => s.ChangedAt).ThenBy(s => s.Id).ToListAsync();
        return events.Select(StageEventDto.From).ToList();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var app = await db.Applications.FindAsync(id);
        if (app is null) return NotFound();
        db.Applications.Remove(app);
        await db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Counts per stage, how many applications got any response, and follow-ups due.</summary>
    [HttpGet("/api/stats")]
    public async Task<PipelineStats> Stats()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var counts = await db.Applications.GroupBy(a => a.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var byStatus = Enum.GetValues<ApplicationStatus>().ToDictionary(s => s.ToString(), s => counts.FirstOrDefault(c => c.Key == s)?.Count ?? 0);

        // "Response" = the company moved it past Applied, either forward or to a rejection.
        // Applications still sitting in Saved were never sent, so they don't count.
        var sent = counts.Where(c => c.Key != ApplicationStatus.Saved).Sum(c => c.Count);
        var responded = counts.Where(c => c.Key is ApplicationStatus.Screening or ApplicationStatus.Interviewing
            or ApplicationStatus.Offer or ApplicationStatus.Accepted or ApplicationStatus.Rejected).Sum(c => c.Count);

        var open = db.FollowUps.Where(f => !f.IsCompleted);
        var day = today.Date;
        var overdue = await open.CountAsync(f => f.DueAt < day);
        var upcoming = await open.CountAsync(f => f.DueAt >= day && f.DueAt < day.AddDays(8));

        return new PipelineStats(counts.Sum(c => c.Count), byStatus, sent == 0 ? 0 : Math.Round((double)responded / sent, 3), overdue, upcoming);
    }

    private ApplicationDetail ToDetail(JobApplication a)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return new ApplicationDetail(a.Id, a.Company, a.Position, a.Location, a.JobUrl, a.JobDescription,
            a.SalaryMin, a.SalaryMax, a.Status, a.AppliedOn, a.Notes, a.CreatedAt, a.UpdatedAt,
            a.StageHistory.OrderBy(s => s.ChangedAt).ThenBy(s => s.Id).Select(StageEventDto.From).ToList(),
            a.FollowUps.OrderBy(f => f.DueAt).Select(f => FollowUpDto.From(f, today.Date)).ToList());
    }
}
