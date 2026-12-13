using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobPilot.Tests;

/// <summary>
/// Stands in for the Claude API: records each request body and answers with a canned response,
/// so the Claude code paths can be tested without an API key or network access.
/// </summary>
public class FakeClaudeHandler : HttpMessageHandler
{
    public List<JsonNode> Requests { get; } = new();
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public string StopReason { get; set; } = "end_turn";
    public string ReplyText { get; set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!);
        if (Status != HttpStatusCode.OK)
        {
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent("""{"type":"error","error":{"type":"api_error","message":"test failure"}}""", Encoding.UTF8, "application/json"),
            };
        }
        var body = new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = "claude-opus-5-5",
            content = ReplyText.Length == 0 ? Array.Empty<object>() : new object[] { new { type = "text", text = ReplyText } },
            stop_reason = StopReason,
            stop_sequence = (string?)null,
            usage = new { input_tokens = 100, output_tokens = 50 },
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }

    public AnthropicClient CreateClient() => new()
    {
        ApiKey = "test-key",
        MaxRetries = 0,
        HttpClient = new HttpClient(this),
    };
}

public class ClaudeResumeMatcherTests
{
    private const string Resume = "Built a REST API in C# with ASP.NET Core and Entity Framework Core. Used Git.";
    private const string Job = "We need C#, ASP.NET Core, SQL and Azure.";

    private static (ClaudeResumeMatcher, FakeClaudeHandler) Create()
    {
        var fake = new FakeClaudeHandler();
        return (new ClaudeResumeMatcher(fake.CreateClient(), new MatchingOptions(), NullLogger<ClaudeResumeMatcher>.Instance), fake);
    }

    [Fact]
    public async Task Reads_Claudes_json_answer()
    {
        var (matcher, fake) = Create();
        fake.ReplyText = """
            {"score": 72, "matchedSkills": ["C#", "ASP.NET Core"], "missingSkills": ["Azure"],
             "suggestions": ["Mention the SQLite database you designed."], "summary": "A solid fit."}
            """;

        var result = await matcher.AnalyzeAsync(Resume, Job);

        Assert.Equal("claude", result.Provider);
        Assert.Equal(72, result.Score);
        Assert.Equal(["C#", "ASP.NET Core"], result.MatchedSkills);
        Assert.Equal(["Azure"], result.MissingSkills);
        Assert.Single(result.Suggestions);
        Assert.Equal("A solid fit.", result.Summary);
    }

    [Fact]
    public async Task Sends_the_model_schema_and_both_texts()
    {
        var (matcher, fake) = Create();
        fake.ReplyText = """{"score": 50, "matchedSkills": [], "missingSkills": [], "suggestions": [], "summary": "ok"}""";

        await matcher.AnalyzeAsync(Resume, Job);

        var req = Assert.Single(fake.Requests);
        Assert.Equal("claude-opus-5-5", (string?)req["model"]);
        Assert.Equal("medium", (string?)req["output_config"]!["effort"]);
        Assert.Equal("json_schema", (string?)req["output_config"]!["format"]!["type"]);
        var schema = req["output_config"]!["format"]!["schema"]!;
        Assert.Equal(5, schema["required"]!.AsArray().Count);
        Assert.False((bool)schema["additionalProperties"]!);
        var userText = req["messages"]![0]!["content"]!.ToJsonString();
        Assert.Contains("Entity Framework Core", userText);
        Assert.Contains("Azure", userText);
    }

    [Fact]
    public async Task Keeps_score_in_range_and_at_most_five_suggestions()
    {
        var (matcher, fake) = Create();
        fake.ReplyText = """
            {"score": 140, "matchedSkills": null, "missingSkills": [], "suggestions": ["1","2","3","4","5","6","7"], "summary": null}
            """;

        var result = await matcher.AnalyzeAsync(Resume, Job);

        Assert.Equal(100, result.Score);
        Assert.Equal(5, result.Suggestions.Count);
        Assert.Empty(result.MatchedSkills);
        Assert.Equal("", result.Summary);
    }

    [Fact]
    public async Task Falls_back_to_keywords_when_Claude_declines()
    {
        var (matcher, fake) = Create();
        fake.StopReason = "refusal";

        var result = await matcher.AnalyzeAsync(Resume, Job);

        Assert.Equal("keyword", result.Provider);
        Assert.Contains("C#", result.MatchedSkills);
    }

    [Fact]
    public async Task Falls_back_to_keywords_when_the_answer_is_not_json()
    {
        var (matcher, fake) = Create();
        fake.ReplyText = "Sorry, here is some prose instead of JSON.";

        var result = await matcher.AnalyzeAsync(Resume, Job);

        Assert.Equal("keyword", result.Provider);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]      // wrong API key
    [InlineData(HttpStatusCode.TooManyRequests)]   // rate limited
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Falls_back_to_keywords_when_the_API_call_fails(HttpStatusCode status)
    {
        var (matcher, fake) = Create();
        fake.Status = status;

        var result = await matcher.AnalyzeAsync(Resume, Job);

        Assert.Equal("keyword", result.Provider);
        Assert.Equal(KeywordResumeMatcher.Analyze(Resume, Job).Score, result.Score);
    }

    [Fact]
    public async Task A_cancelled_request_is_not_swallowed()
    {
        var (matcher, fake) = Create();
        fake.ReplyText = "{}";
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => matcher.AnalyzeAsync(Resume, Job, cts.Token));
    }
}

public class ClaudeCoverLetterWriterTests
{
    private static readonly CoverLetterInput Input = new(
        "Contoso", "Junior .NET Developer", "We need C#, ASP.NET Core and SQL.",
        "Built a REST API in C# with ASP.NET Core and Entity Framework Core.", "friendly", "Saniya");

    private static (ClaudeCoverLetterWriter, FakeClaudeHandler) Create()
    {
        var fake = new FakeClaudeHandler();
        return (new ClaudeCoverLetterWriter(fake.CreateClient(), new MatchingOptions(), NullLogger<ClaudeCoverLetterWriter>.Instance), fake);
    }

    [Fact]
    public async Task Returns_Claudes_letter()
    {
        var (writer, fake) = Create();
        fake.ReplyText = "\n  Dear Contoso Hiring Team,\n\nI built a REST API in C#...\n\nSaniya\n";

        var draft = await writer.DraftAsync(Input);

        Assert.Equal("claude", draft.Provider);
        Assert.StartsWith("Dear Contoso Hiring Team,", draft.Text);
        Assert.EndsWith("Saniya", draft.Text);
    }

    [Fact]
    public async Task Sends_company_role_tone_name_posting_and_resume()
    {
        var (writer, fake) = Create();
        fake.ReplyText = "Dear Contoso...";

        await writer.DraftAsync(Input);

        var req = Assert.Single(fake.Requests);
        Assert.Equal("claude-opus-5-5", (string?)req["model"]);
        var userText = (string?)req["messages"]![0]!["content"] ?? req["messages"]![0]!["content"]!.ToJsonString();
        foreach (var expected in new[] { "Company: Contoso", "Role: Junior .NET Developer", "Tone: friendly", "Applicant name: Saniya", "<job_posting>", "Entity Framework Core" })
            Assert.Contains(expected, userText);
    }

    [Fact]
    public async Task Uses_the_template_when_Claude_declines()
    {
        var (writer, fake) = Create();
        fake.StopReason = "refusal";
        fake.ReplyText = "I can't help with that.";

        var draft = await writer.DraftAsync(Input);

        Assert.Equal("template", draft.Provider);
        Assert.StartsWith("Dear Contoso Hiring Team,", draft.Text);
    }

    [Fact]
    public async Task Uses_the_template_when_Claude_returns_nothing()
    {
        var (writer, fake) = Create();
        fake.ReplyText = "";

        Assert.Equal("template", (await writer.DraftAsync(Input)).Provider);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Uses_the_template_when_the_API_call_fails(HttpStatusCode status)
    {
        var (writer, fake) = Create();
        fake.Status = status;

        var draft = await writer.DraftAsync(Input);

        Assert.Equal("template", draft.Provider);
        Assert.EndsWith("Saniya", draft.Text);
    }
}

/// <summary>Runs the whole API with the Claude services switched on, talking to the fake Claude.</summary>
public class ClaudeApiTests : IDisposable
{
    private readonly ClaudeFactory _factory = new();

    private class ClaudeFactory : JobPilotFactory
    {
        public FakeClaudeHandler Claude { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<AnthropicClient>();
                services.AddSingleton(Claude.CreateClient());
                services.RemoveAll<IResumeMatcher>();
                services.AddScoped<IResumeMatcher, ClaudeResumeMatcher>();
                services.RemoveAll<ICoverLetterWriter>();
                services.AddScoped<ICoverLetterWriter, ClaudeCoverLetterWriter>();
            });
        }
    }

    private async Task<(HttpClient http, int appId, int resumeId)> Seed()
    {
        var http = await _factory.CreateSignedInClient("claude");
        var app = await (await http.PostAsJsonAsync("/api/applications", new CreateApplicationRequest(
            "Contoso", "Junior .NET Developer", null, null, "We need C#, ASP.NET Core and Azure.", null, null, null, null, null)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var resume = await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Main", "C# and ASP.NET Core APIs.")))
            .Content.ReadFromJsonAsync<JsonElement>();
        return (http, app.GetProperty("id").GetInt32(), resume.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Match_endpoint_saves_Claudes_result()
    {
        var (http, appId, resumeId) = await Seed();
        _factory.Claude.ReplyText = """{"score": 64, "matchedSkills": ["C#"], "missingSkills": ["Azure"], "suggestions": [], "summary": "Close."}""";

        var res = await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId));
        res.EnsureSuccessStatusCode();
        var saved = await http.GetFromJsonAsync<List<MatchResultDto>>($"/api/applications/{appId}/matches");

        var match = Assert.Single(saved!);
        Assert.Equal("claude", match.Provider);
        Assert.Equal(64, match.Score);
        Assert.Equal("Close.", match.Summary);
    }

    [Fact]
    public async Task Cover_letter_endpoint_saves_Claudes_letter()
    {
        var (http, appId, resumeId) = await Seed();
        _factory.Claude.ReplyText = "Dear Contoso Hiring Team,\n\nHello from Claude.";

        var res = await http.PostAsJsonAsync($"/api/applications/{appId}/cover-letter", new CoverLetterRequest(resumeId, "concise", "Saniya"));
        res.EnsureSuccessStatusCode();
        var letter = await res.Content.ReadFromJsonAsync<CoverLetterDto>();

        Assert.Equal("claude", letter!.Provider);
        Assert.Contains("Hello from Claude.", letter.Text);
    }

    [Fact]
    public async Task Endpoints_still_answer_when_Claude_is_down()
    {
        var (http, appId, resumeId) = await Seed();
        _factory.Claude.Status = HttpStatusCode.ServiceUnavailable;

        var match = await (await http.PostAsJsonAsync($"/api/applications/{appId}/match", new MatchApplicationRequest(resumeId)))
            .Content.ReadFromJsonAsync<MatchResultDto>();
        var letter = await (await http.PostAsJsonAsync($"/api/applications/{appId}/cover-letter", new CoverLetterRequest(resumeId, null, null)))
            .Content.ReadFromJsonAsync<CoverLetterDto>();

        Assert.Equal("keyword", match!.Provider);
        Assert.Equal("template", letter!.Provider);
    }

    public void Dispose() => _factory.Dispose();
}
