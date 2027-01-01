using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;

namespace JobPilot.Tests;

public class ApiTests : IClassFixture<JobPilotFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly JobPilotFactory _factory;
    private readonly HttpClient _http;

    public ApiTests(JobPilotFactory factory)
    {
        _factory = factory;
        // Each test class instance is a fresh user, so tests don't see each other's data.
        _http = factory.CreateSignedInClient().GetAwaiter().GetResult();
    }

    private async Task<ApplicationDetail> CreateApplication(string company = "Acme", string? description = null, ApplicationStatus? status = null)
    {
        var res = await _http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest(company, "Junior .NET Developer", "Toronto, ON", null, description, null, null, status, null, null), Json);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
    }

    [Theory]
    [InlineData("/favicon.ico")]
    [InlineData("/jobpilot-icon.svg")]
    [InlineData("/jobpilot-icon-32.png")]
    public async Task Job_Pilot_serves_its_own_tab_icon(string path)
    {
        var res = await _factory.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("image/", res.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Create_then_get_returns_the_application_with_its_first_stage()
    {
        var created = await CreateApplication("Shopify");

        var fetched = await _http.GetFromJsonAsync<ApplicationDetail>($"/api/applications/{created.Id}", Json);

        Assert.Equal("Shopify", fetched!.Company);
        Assert.Equal(ApplicationStatus.Saved, fetched.Status);
        Assert.Single(fetched.StageHistory);
        Assert.Null(fetched.AppliedOn);
    }

    [Fact]
    public async Task Create_rejects_missing_company()
    {
        var res = await _http.PostAsJsonAsync("/api/applications", new { position = "Dev" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Changing_status_records_history_and_sets_applied_date()
    {
        var app = await CreateApplication();

        await _http.PatchAsJsonAsync($"/api/applications/{app.Id}/status", new ChangeStatusRequest(ApplicationStatus.Applied, "Sent via LinkedIn"), Json);
        var res = await _http.PatchAsJsonAsync($"/api/applications/{app.Id}/status", new ChangeStatusRequest(ApplicationStatus.Interviewing, null), Json);
        var updated = (await res.Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;

        Assert.Equal(ApplicationStatus.Interviewing, updated.Status);
        Assert.Equal(_factory.Clock.Now.UtcDateTime, updated.AppliedOn);
        Assert.Equal(
            new ApplicationStatus?[] { null, ApplicationStatus.Saved, ApplicationStatus.Applied },
            updated.StageHistory.Select(s => s.FromStatus));
        Assert.Equal("Sent via LinkedIn", updated.StageHistory[1].Note);
    }

    [Fact]
    public async Task List_filters_by_status()
    {
        var offer = await CreateApplication("OfferCo", status: ApplicationStatus.Offer);
        await CreateApplication("SavedCo");

        var list = await _http.GetFromJsonAsync<List<ApplicationSummary>>("/api/applications?status=Offer", Json);

        Assert.Contains(list!, a => a.Id == offer.Id);
        Assert.All(list!, a => Assert.Equal(ApplicationStatus.Offer, a.Status));
    }

    [Fact]
    public async Task Upcoming_follow_ups_include_overdue_and_exclude_completed_and_far_future()
    {
        var app = await CreateApplication("FollowCo");
        var now = _factory.Clock.Now.UtcDateTime;
        async Task<FollowUpDto> Add(string title, DateTime due) =>
            (await (await _http.PostAsJsonAsync($"/api/applications/{app.Id}/followups", new CreateFollowUpRequest(title, null, due), Json))
                .Content.ReadFromJsonAsync<FollowUpDto>(Json))!;

        var overdue = await Add("Email recruiter", now.AddDays(-1));
        var soon = await Add("Send thank-you note", now.AddDays(2));
        var later = await Add("Check in again", now.AddDays(30));
        var done = await Add("Already done", now.AddDays(1));
        await _http.PostAsync($"/api/followups/{done.Id}/complete", null);

        var upcoming = (await _http.GetFromJsonAsync<List<FollowUpDto>>("/api/followups/upcoming?days=7", Json))!
            .Where(f => f.ApplicationId == app.Id).ToList();

        Assert.Equal(new[] { overdue.Id, soon.Id }, upcoming.Select(f => f.Id));
        Assert.True(upcoming[0].IsOverdue);
        Assert.False(upcoming[1].IsOverdue);
        Assert.DoesNotContain(upcoming, f => f.Id == later.Id);
    }

    [Theory]
    [InlineData("2026-12-31T15:52:00Z")] // 10:52 in Toronto
    [InlineData("2027-01-01T04:30:00Z")] // 23:30 on Dec 31 in Toronto, already Jan 1 in UTC
    public async Task A_follow_up_due_today_in_the_users_time_zone_is_not_overdue(string utcNow)
    {
        var saved = _factory.Clock.Now;
        _factory.Clock.Now = DateTimeOffset.Parse(utcNow);
        try
        {
            var http = await _factory.CreateSignedInClient();
            http.DefaultRequestHeaders.Add("X-Time-Zone", "America/Toronto");
            var app = (await (await http.PostAsJsonAsync("/api/applications", new CreateApplicationRequest("TodayCo", "Dev", null, null, null, null, null, null, null, null), Json))
                .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
            async Task<FollowUpDto> Add(string title, string date) =>
                (await (await http.PostAsJsonAsync($"/api/applications/{app.Id}/followups", new CreateFollowUpRequest(title, null, DateTime.Parse(date)), Json))
                    .Content.ReadFromJsonAsync<FollowUpDto>(Json))!;

            var today = await Add("Email the recruiter", "2026-12-31T00:00:00");
            var yesterday = await Add("Send thank-you note", "2026-12-30T00:00:00");

            Assert.True(today.IsDueToday);
            Assert.False(today.IsOverdue);
            Assert.True(yesterday.IsOverdue);

            var stats = (await http.GetFromJsonAsync<PipelineStats>("/api/stats", Json))!;
            Assert.Equal(1, stats.OverdueFollowUps);
            var detail = (await http.GetFromJsonAsync<ApplicationDetail>($"/api/applications/{app.Id}", Json))!;
            Assert.Equal(new[] { true, false }, detail.FollowUps.Select(f => f.IsOverdue));
        }
        finally { _factory.Clock.Now = saved; }
    }

    [Fact]
    public async Task Matching_a_saved_resume_stores_the_result()
    {
        var app = await CreateApplication("MatchCo", "We need C#, ASP.NET Core, SQL Server and Docker experience.");
        var resume = (await (await _http.PostAsJsonAsync("/api/resumes",
            new CreateResumeRequest("Main resume", "Built REST APIs in C# and ASP.NET Core backed by PostgreSQL."), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        var res = await _http.PostAsJsonAsync($"/api/applications/{app.Id}/match", new MatchApplicationRequest(resume.Id), Json);
        res.EnsureSuccessStatusCode();
        var match = (await res.Content.ReadFromJsonAsync<MatchResultDto>(Json))!;

        Assert.Equal("keyword", match.Provider);
        Assert.Equal(50, match.Score);
        Assert.Equal(new[] { "C#", "ASP.NET Core" }, match.MatchedSkills);
        Assert.Equal(new[] { "SQL Server", "Docker" }, match.MissingSkills);

        var history = await _http.GetFromJsonAsync<List<MatchResultDto>>($"/api/applications/{app.Id}/matches", Json);
        Assert.Single(history!);

        var summary = (await _http.GetFromJsonAsync<List<ApplicationSummary>>("/api/applications?search=MatchCo", Json))!.Single();
        Assert.Equal(50, summary.BestMatchScore);
    }

    [Fact]
    public async Task Matching_without_a_job_description_is_a_validation_error()
    {
        var app = await CreateApplication("NoDescCo");
        var res = await _http.PostAsJsonAsync($"/api/applications/{app.Id}/match", new MatchApplicationRequest(1), Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Deleting_an_application_removes_it()
    {
        var app = await CreateApplication("GoneCo");
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/applications/{app.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/applications/{app.Id}")).StatusCode);
    }

    [Fact]
    public async Task Cover_letter_uses_the_template_writer_offline_and_names_shared_skills()
    {
        var app = await CreateApplication("Wealthsimple", "We need C#, ASP.NET Core and Docker experience.");
        var resume = (await (await _http.PostAsJsonAsync("/api/resumes",
            new CreateResumeRequest("Cover letter resume", "Built REST APIs in C# and ASP.NET Core."), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        var res = await _http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter",
            new CoverLetterRequest(resume.Id, "friendly", "Saniya"), Json);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var letter = (await res.Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;

        Assert.Equal("template", letter.Provider);
        Assert.Contains("Junior .NET Developer position at Wealthsimple", letter.Text);
        Assert.Contains("C# and ASP.NET Core", letter.Text);
        Assert.DoesNotContain("Docker", letter.Text);
        Assert.EndsWith("Saniya", letter.Text);
    }

    [Fact]
    public async Task Cover_letter_needs_a_job_description_and_a_valid_tone()
    {
        var app = await CreateApplication("NoDescCo");
        var res = await _http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(1, null, null), Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var withDesc = await CreateApplication("ToneCo", "C# role");
        res = await _http.PostAsJsonAsync($"/api/applications/{withDesc.Id}/cover-letter", new { resumeId = 1, tone = "angry" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Root_serves_the_board_ui()
    {
        var html = await _http.GetStringAsync("/");
        Assert.Contains("<title>JobPilot</title>", html);
        var js = await _http.GetAsync("/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
    }

    [Fact]
    public async Task Cover_letters_are_saved_listed_edited_and_deleted()
    {
        var app = await CreateApplication("LetterCo", "C# and SQL role");
        var resume = (await (await _http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("CV", "C# developer"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;
        var first = (await (await _http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(resume.Id, "concise", null), Json))
            .Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;
        await _http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(resume.Id, null, null), Json);

        var list = (await _http.GetFromJsonAsync<List<CoverLetterDto>>($"/api/applications/{app.Id}/cover-letters", Json))!;
        Assert.Equal(2, list.Count);
        Assert.Equal("concise", list.Single(l => l.Id == first.Id).Tone);

        var edited = await _http.PutAsJsonAsync($"/api/cover-letters/{first.Id}", new UpdateCoverLetterRequest("My edited letter"), Json);
        Assert.Equal("My edited letter", (await edited.Content.ReadFromJsonAsync<CoverLetterDto>(Json))!.Text);
        Assert.Equal("My edited letter", (await _http.GetFromJsonAsync<CoverLetterDto>($"/api/cover-letters/{first.Id}", Json))!.Text);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/cover-letters/{first.Id}")).StatusCode);
        Assert.Single((await _http.GetFromJsonAsync<List<CoverLetterDto>>($"/api/applications/{app.Id}/cover-letters", Json))!);
    }

    [Fact]
    public async Task Health_endpoint_is_public()
    {
        var res = await _factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }
}
