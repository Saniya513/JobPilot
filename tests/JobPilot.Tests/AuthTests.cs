using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobPilot.Api.Dtos;

namespace JobPilot.Tests;

public class AuthTests(JobPilotFactory factory) : IClassFixture<JobPilotFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task Register_then_login_returns_a_token_that_works()
    {
        var http = factory.CreateClient();
        var email = $"saniya-{Guid.NewGuid():N}@example.com";

        var reg = await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email.ToUpperInvariant(), "CorrectHorse9", "Saniya"));
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        var login = await http.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "CorrectHorse9"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        Assert.Equal(email, auth.User.Email); // stored lower-case

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        var me = await http.GetFromJsonAsync<UserDto>("/api/auth/me", Json);
        Assert.Equal("Saniya", me!.DisplayName);
    }

    [Fact]
    public async Task Login_with_wrong_password_or_unknown_email_is_401()
    {
        var http = factory.CreateClient();
        var email = $"x-{Guid.NewGuid():N}@example.com";
        await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, "CorrectHorse9", "X"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "wrong-password"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new LoginRequest("nobody@example.com", "CorrectHorse9"))).StatusCode);
    }

    [Fact]
    public async Task Register_rejects_duplicate_email_and_short_password()
    {
        var http = factory.CreateClient();
        var email = $"dup-{Guid.NewGuid():N}@example.com";
        await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, "CorrectHorse9", "A"));

        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, "CorrectHorse9", "B"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest($"new-{email}", "short", "C"))).StatusCode);
    }

    [Fact]
    public async Task Api_requires_a_token()
    {
        var http = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/resumes")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/stats")).StatusCode);

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-real-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/applications")).StatusCode);
    }

    [Fact]
    public async Task Users_only_see_their_own_data()
    {
        var alice = await factory.CreateSignedInClient("alice");
        var bob = await factory.CreateSignedInClient("bob");

        var created = await alice.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("AliceCo", "Dev", null, null, "C# role", null, null, null, null, null), Json);
        var app = (await created.Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        await alice.PostAsJsonAsync($"/api/applications/{app.Id}/followups", new CreateFollowUpRequest("Call", null, DateTime.UtcNow), Json);
        var resume = (await (await alice.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Alice CV", "C#"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        // Bob can't list, read, change or delete Alice's things.
        Assert.Empty((await bob.GetFromJsonAsync<List<ApplicationSummary>>("/api/applications", Json))!);
        Assert.Empty((await bob.GetFromJsonAsync<List<ResumeDto>>("/api/resumes", Json))!);
        Assert.Empty((await bob.GetFromJsonAsync<List<FollowUpDto>>("/api/followups/upcoming?days=30", Json))!);
        Assert.Equal(0, (await bob.GetFromJsonAsync<PipelineStats>("/api/stats", Json))!.Total);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/applications/{app.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/applications/{app.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/resumes/{resume.Id}")).StatusCode);

        // Bob can't match his application against Alice's resume either.
        var bobApp = (await (await bob.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("BobCo", "Dev", null, null, "C# role", null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        Assert.Equal(HttpStatusCode.BadRequest, (await bob.PostAsJsonAsync($"/api/applications/{bobApp.Id}/match", new MatchApplicationRequest(resume.Id), Json)).StatusCode);

        // Alice still has everything.
        Assert.Single((await alice.GetFromJsonAsync<List<ApplicationSummary>>("/api/applications", Json))!);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync($"/api/applications/{app.Id}")).StatusCode);
    }
}
