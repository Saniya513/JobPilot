using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobPilot.Tests;

/// <summary>Stands in for a local Ollama server: records each request and answers with <see cref="Reply"/>.</summary>
public class FakeOllamaHandler : HttpMessageHandler
{
    public List<JsonNode> Requests { get; } = new();
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public string Reply { get; set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        lock (Requests) Requests.Add(sent);
        if (Status != HttpStatusCode.OK) return new HttpResponseMessage(Status) { Content = new StringContent("model not found") };
        var body = JsonSerializer.Serialize(new { model = "qwen2.5:7b", message = new { role = "assistant", content = Reply }, done = true });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

public class OllamaFactory : JobPilotFactory
{
    public FakeOllamaHandler Ollama { get; } = new();

    protected override void ConfigureSettings(IWebHostBuilder builder) => builder.UseSetting("Ollama:BaseUrl", "http://ollama.test:11434");

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IResumeMatcher>();
        services.AddScoped<IResumeMatcher, OllamaResumeMatcher>();
        services.RemoveAll<ICoverLetterWriter>();
        services.AddScoped<ICoverLetterWriter, OllamaCoverLetterWriter>();
        services.AddHttpClient<OllamaClient>().ConfigurePrimaryHttpMessageHandler(() => Ollama);
    }
}

public class OllamaTests(OllamaFactory factory) : IClassFixture<OllamaFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private async Task<(HttpClient Http, int AppId, int ResumeId)> Setup(string description, string resume)
    {
        var http = await factory.CreateSignedInClient();
        var app = (await (await http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("Maple Tech", "Junior .NET Developer", null, null, description, null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        var r = (await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Resume", resume), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;
        return (http, app.Id, r.Id);
    }

    [Fact]
    public async Task Matching_uses_the_local_model_and_sends_a_schema()
    {
        factory.Ollama.Status = HttpStatusCode.OK;
        factory.Ollama.Reply = """{"requirements":[{"name":"C#","mustHave":true,"status":"met"},{"name":"SQL","mustHave":true,"status":"partial"},{"name":"Azure","mustHave":false,"status":"missing"}],"suggestions":["Add an Azure project if you have one."],"summary":"Good fit. Azure is missing."}""";
        var (http, appId, resumeId) = await Setup("C#, SQL and Azure, unique posting 1", "C# and SQL projects");

        var match = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId), Json))
            .Content.ReadFromJsonAsync<MatchResultDto>(Json))!;

        Assert.Equal("ollama", match.Provider);
        Assert.Equal(60, match.Score); // (2 + 1 + 0) of 5
        Assert.Equal(new[] { "C#", "SQL" }, match.MatchedSkills);
        Assert.Equal(new[] { "Azure" }, match.MissingSkills);
        JsonNode sent;
        lock (factory.Ollama.Requests) sent = factory.Ollama.Requests.Last();
        Assert.Equal("qwen2.5:7b", sent["model"]!.GetValue<string>());
        Assert.False(sent["stream"]!.GetValue<bool>());
        Assert.Equal("object", sent["format"]!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "not json at all")]
    [InlineData(HttpStatusCode.OK, """{"requirements":[],"suggestions":[],"summary":""}""")]
    public async Task Matching_falls_back_to_keywords_when_the_model_fails(HttpStatusCode status, string reply)
    {
        factory.Ollama.Status = status;
        factory.Ollama.Reply = reply;
        var (http, appId, resumeId) = await Setup($"C# and SQL {Guid.NewGuid()}", "C# developer");

        var match = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId), Json))
            .Content.ReadFromJsonAsync<MatchResultDto>(Json))!;
        Assert.Equal("keyword", match.Provider);
    }

    [Fact]
    public async Task Missing_must_haves_cap_the_score_and_long_labels_are_shortened()
    {
        factory.Ollama.Status = HttpStatusCode.OK;
        factory.Ollama.Reply = """
            {"requirements":[
              {"name":"Java","mustHave":true,"status":"met"},{"name":"SQL","mustHave":true,"status":"met"},
              {"name":"Spring Boot","mustHave":true,"status":"met"},{"name":"REST APIs","mustHave":true,"status":"met"},
              {"name":"2+ years experience","mustHave":true,"status":"missing"},
              {"name":"Ability to work under pressure and manage deadlines or unexpected changes in expectations","mustHave":false,"status":"missing"}],
             "suggestions":[],"summary":"Strong skills. You don't have 2 years of experience yet."}
            """;
        var (http, appId, resumeId) = await Setup($"Java developer, 2+ years {Guid.NewGuid()}", "Java intern");

        var match = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId), Json))
            .Content.ReadFromJsonAsync<MatchResultDto>(Json))!;

        Assert.Equal(70, match.Score); // 8 of 11 would be 73, but one missing must-have caps it at 70
        Assert.Equal("2+ years experience", match.MissingSkills[0]);
        Assert.All(match.MissingSkills, s => Assert.True(s.Length <= 41, s));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 70)]
    [InlineData(2, 55)]
    [InlineData(3, 40)]
    public void Each_missing_must_have_lowers_the_cap(int missingMustHaves, int expected)
    {
        var reqs = Enumerable.Range(0, 20).Select(i => new OllamaResumeMatcher.Requirement($"Skill {i}", true, "met"))
            .Concat(Enumerable.Range(0, missingMustHaves).Select(i => new OllamaResumeMatcher.Requirement($"Gap {i}", true, "missing")))
            .ToList();
        Assert.Equal(expected, OllamaResumeMatcher.Score(reqs));
    }

    [Fact]
    public async Task Cover_letters_strip_a_number_code_from_the_company_name()
    {
        factory.Ollama.Status = HttpStatusCode.ServiceUnavailable;
        var http = await factory.CreateSignedInClient();
        var app = (await (await http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("08763 Citi Canada", "Junior Java Developer", null, null, "Java and SQL", null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        var r = (await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Resume", "Built a Java REST API"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        var letter = (await (await http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(r.Id, null, "Saniya"), Json))
            .Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;
        Assert.Contains("Citi Canada", letter.Text);
        Assert.DoesNotContain("08763", letter.Text);
    }

    [Fact]
    public async Task A_saved_resume_can_be_edited_and_old_scores_stay()
    {
        factory.Ollama.Status = HttpStatusCode.ServiceUnavailable;
        var (http, appId, resumeId) = await Setup($"C# and SQL {Guid.NewGuid()}", "C# developer");
        var before = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId), Json))
            .Content.ReadFromJsonAsync<MatchResultDto>(Json))!;

        var res = await http.PutAsJsonAsync($"/api/resumes/{resumeId}", new CreateResumeRequest("Resume v2", "C# and SQL developer"), Json);
        res.EnsureSuccessStatusCode();
        var updated = (await http.GetFromJsonAsync<ResumeDto>($"/api/resumes/{resumeId}", Json))!;
        Assert.Equal("Resume v2", updated.Name);
        Assert.Equal("C# and SQL developer", updated.Content);

        var matches = (await http.GetFromJsonAsync<List<MatchResultDto>>($"/api/applications/{appId}/matches", Json))!;
        Assert.Equal(before.Score, Assert.Single(matches).Score);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsJsonAsync("/api/resumes/999999", new CreateResumeRequest("x", "y"), Json)).StatusCode);
    }

    [Fact]
    public async Task Cover_letters_come_from_the_local_model_without_markdown()
    {
        factory.Ollama.Status = HttpStatusCode.OK;
        factory.Ollama.Reply = "**Dear Maple Tech Hiring Team,**\n\n" + string.Concat(Enumerable.Repeat("I built a REST API in C# for my Money Transfer project. ", 6)) + "\n\nSincerely,\nSaniya";
        var (http, appId, resumeId) = await Setup("C# APIs", "Money Transfer project: REST API in C#");

        var letter = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/cover-letter", new CoverLetterRequest(resumeId, null, "Saniya"), Json))
            .Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;
        Assert.Equal("ollama", letter.Provider);
        Assert.StartsWith("Dear Maple Tech Hiring Team,", letter.Text);
        Assert.DoesNotContain("**", letter.Text);
    }

    [Fact]
    public async Task Cover_letters_fall_back_to_the_template_when_Ollama_is_not_running()
    {
        factory.Ollama.Status = HttpStatusCode.ServiceUnavailable;
        var (http, appId, resumeId) = await Setup("C# APIs", "Built a REST API in C# and ASP.NET Core");

        var letter = (await (await http.PostAsJsonAsync($"/api/applications/{appId}/cover-letter", new CoverLetterRequest(resumeId, null, "Saniya"), Json))
            .Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;
        Assert.Equal("template", letter.Provider);
    }
}
