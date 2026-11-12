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
        _http = factory.CreateClient();
    }

    private async Task<ApplicationDetail> CreateApplication(string company = "Acme", string? description = null, ApplicationStatus? status = null)
    {
        var res = await _http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest(company, "Junior .NET Developer", "Toronto, ON", null, description, null, null, status, null, null), Json);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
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
}
