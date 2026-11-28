using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Controllers;

[ApiController]
public class MatchingController(JobPilotDbContext db, IResumeMatcher matcher, ICoverLetterWriter writer, TimeProvider clock) : ControllerBase
{
    // ---- Resumes ----

    [HttpGet("api/resumes")]
    public async Task<IEnumerable<ResumeDto>> ListResumes() =>
        (await db.Resumes.AsNoTracking().OrderByDescending(r => r.CreatedAt).ToListAsync()).Select(ResumeDto.From);

    [HttpGet("api/resumes/{id:int}")]
    public async Task<ActionResult<ResumeDto>> GetResume(int id)
    {
        var r = await db.Resumes.FindAsync(id);
        return r is null ? NotFound() : ResumeDto.From(r);
    }

    [HttpPost("api/resumes")]
    public async Task<ActionResult<ResumeDto>> CreateResume(CreateResumeRequest req)
    {
        var resume = new Resume { Name = req.Name.Trim(), Content = req.Content, CreatedAt = clock.GetUtcNow().UtcDateTime };
        db.Resumes.Add(resume);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetResume), new { id = resume.Id }, ResumeDto.From(resume));
    }

    [HttpDelete("api/resumes/{id:int}")]
    public async Task<IActionResult> DeleteResume(int id)
    {
        var r = await db.Resumes.FindAsync(id);
        if (r is null) return NotFound();
        db.Resumes.Remove(r);
        await db.SaveChangesAsync();
        return NoContent();
    }

    // ---- Matching ----

    /// <summary>Score a saved resume against a saved application's job description, and keep the result.</summary>
    [HttpPost("api/applications/{applicationId:int}/match")]
    public async Task<ActionResult<MatchResultDto>> MatchApplication(int applicationId, MatchApplicationRequest req, CancellationToken ct)
    {
        var app = await db.Applications.FindAsync([applicationId], ct);
        if (app is null) return NotFound();
        if (string.IsNullOrWhiteSpace(app.JobDescription))
            return ValidationProblem(detail: "Add the job description to this application before matching.");

        var resume = await db.Resumes.FindAsync([req.ResumeId], ct);
        if (resume is null) return ValidationProblem(detail: $"Resume {req.ResumeId} does not exist.");

        var analysis = await matcher.AnalyzeAsync(resume.Content, app.JobDescription, ct);
        var result = new MatchResult
        {
            JobApplicationId = app.Id,
            ResumeId = resume.Id,
            Score = analysis.Score,
            MatchedSkills = analysis.MatchedSkills,
            MissingSkills = analysis.MissingSkills,
            Suggestions = analysis.Suggestions,
            Summary = analysis.Summary,
            Provider = analysis.Provider,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.MatchResults.Add(result);
        await db.SaveChangesAsync(ct);
        return MatchResultDto.From(result);
    }

    [HttpGet("api/applications/{applicationId:int}/matches")]
    public async Task<ActionResult<IEnumerable<MatchResultDto>>> ListMatches(int applicationId)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == applicationId)) return NotFound();
        var results = await db.MatchResults.AsNoTracking().Where(m => m.JobApplicationId == applicationId)
            .OrderByDescending(m => m.CreatedAt).ToListAsync();
        return results.Select(MatchResultDto.From).ToList();
    }

    /// <summary>Score any resume text against any job description without saving anything.</summary>
    [HttpPost("api/match")]
    public async Task<MatchResultDto> QuickMatch(QuickMatchRequest req, CancellationToken ct)
    {
        var a = await matcher.AnalyzeAsync(req.ResumeText, req.JobDescription, ct);
        return new MatchResultDto(0, null, null, a.Score, a.MatchedSkills, a.MissingSkills, a.Suggestions, a.Summary, a.Provider, clock.GetUtcNow().UtcDateTime);
    }

    // ---- Cover letters ----

    /// <summary>Draft a cover letter for this application, based on a saved resume. Nothing is saved.</summary>
    [HttpPost("api/applications/{applicationId:int}/cover-letter")]
    public async Task<ActionResult<CoverLetterDto>> CoverLetter(int applicationId, CoverLetterRequest req, CancellationToken ct)
    {
        var app = await db.Applications.FindAsync([applicationId], ct);
        if (app is null) return NotFound();
        if (string.IsNullOrWhiteSpace(app.JobDescription))
            return ValidationProblem(detail: "Add the job description to this application before drafting a cover letter.");

        var resume = await db.Resumes.FindAsync([req.ResumeId], ct);
        if (resume is null) return ValidationProblem(detail: $"Resume {req.ResumeId} does not exist.");

        var draft = await writer.DraftAsync(new CoverLetterInput(app.Company, app.Position, app.JobDescription, resume.Content, req.Tone, req.ApplicantName), ct);
        return new CoverLetterDto(app.Id, resume.Id, draft.Text, draft.Provider, clock.GetUtcNow().UtcDateTime);
    }
}
