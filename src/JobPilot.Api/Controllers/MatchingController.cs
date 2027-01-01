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
public class MatchingController(JobPilotDbContext db, IResumeMatcher matcher, ICoverLetterWriter writer, ICurrentUser currentUser, TimeProvider clock) : ControllerBase
{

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
        var resume = new Resume { UserId = currentUser.UserId!.Value, Name = req.Name.Trim(), Content = req.Content, CreatedAt = clock.GetUtcNow().UtcDateTime };
        db.Resumes.Add(resume);
        await db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetResume), new { id = resume.Id }, ResumeDto.From(resume));
    }

    /// <summary>Change a saved resume. Match scores and letters made from the old text stay as they were.</summary>
    [HttpPut("api/resumes/{id:int}")]
    public async Task<ActionResult<ResumeDto>> UpdateResume(int id, CreateResumeRequest req)
    {
        var r = await db.Resumes.FindAsync(id);
        if (r is null) return NotFound();
        r.Name = req.Name.Trim();
        r.Content = req.Content;
        await db.SaveChangesAsync();
        return ResumeDto.From(r);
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

        // Not cancelled when the browser goes away: a local model can take minutes, and the result is saved either way,
        // so closing the panel or refreshing the page doesn't throw the work away.
        var analysis = await matcher.AnalyzeAsync(resume.Content, app.JobDescription, CancellationToken.None);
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
        await db.SaveChangesAsync(CancellationToken.None);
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

    /// <summary>Draft a cover letter for this application from a saved resume. The draft is saved so you can edit it later.</summary>
    [HttpPost("api/applications/{applicationId:int}/cover-letter")]
    public async Task<ActionResult<CoverLetterDto>> CoverLetter(int applicationId, CoverLetterRequest req, CancellationToken ct)
    {
        var app = await db.Applications.FindAsync([applicationId], ct);
        if (app is null) return NotFound();
        if (string.IsNullOrWhiteSpace(app.JobDescription))
            return ValidationProblem(detail: "Add the job description to this application before drafting a cover letter.");

        var resume = await db.Resumes.FindAsync([req.ResumeId], ct);
        if (resume is null) return ValidationProblem(detail: $"Resume {req.ResumeId} does not exist.");

        // Like matching, finish and save the draft even if the browser stops waiting.
        var company = JobPostingParser.CleanCompany(app.Company);
        var draft = await writer.DraftAsync(new CoverLetterInput(company, app.Position, app.JobDescription, resume.Content, req.Tone, req.ApplicantName), CancellationToken.None);
        var now = clock.GetUtcNow().UtcDateTime;
        var letter = new CoverLetter
        {
            JobApplicationId = app.Id,
            ResumeId = resume.Id,
            Tone = (req.Tone ?? "professional").ToLowerInvariant(),
            Text = draft.Text,
            Provider = draft.Provider,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.CoverLetters.Add(letter);
        await db.SaveChangesAsync(CancellationToken.None);
        return CreatedAtAction(nameof(GetCoverLetter), new { id = letter.Id }, CoverLetterDto.From(letter));
    }

    /// <summary>Saved cover letters for this application, newest first.</summary>
    [HttpGet("api/applications/{applicationId:int}/cover-letters")]
    public async Task<ActionResult<IEnumerable<CoverLetterDto>>> ListCoverLetters(int applicationId)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == applicationId)) return NotFound();
        var letters = await db.CoverLetters.AsNoTracking().Where(c => c.JobApplicationId == applicationId)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).ToListAsync();
        return letters.Select(CoverLetterDto.From).ToList();
    }

    [HttpGet("api/cover-letters/{id:int}")]
    public async Task<ActionResult<CoverLetterDto>> GetCoverLetter(int id)
    {
        var letter = await db.CoverLetters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        return letter is null ? NotFound() : CoverLetterDto.From(letter);
    }

    /// <summary>Save your edits to a cover letter.</summary>
    [HttpPut("api/cover-letters/{id:int}")]
    public async Task<ActionResult<CoverLetterDto>> UpdateCoverLetter(int id, UpdateCoverLetterRequest req)
    {
        var letter = await db.CoverLetters.FirstOrDefaultAsync(c => c.Id == id);
        if (letter is null) return NotFound();
        letter.Text = req.Text;
        letter.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();
        return CoverLetterDto.From(letter);
    }

    [HttpDelete("api/cover-letters/{id:int}")]
    public async Task<IActionResult> DeleteCoverLetter(int id)
    {
        var letter = await db.CoverLetters.FirstOrDefaultAsync(c => c.Id == id);
        if (letter is null) return NotFound();
        db.CoverLetters.Remove(letter);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
