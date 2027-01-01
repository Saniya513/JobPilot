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

/// <summary>Stands in for a hosted OpenAI-compatible API such as Gemini's: records each request and answers with <see cref="Reply"/>.</summary>
public class FakeOpenAiHandler : HttpMessageHandler
{
    public List<(Uri Url, string? Auth, JsonNode Body)> Requests { get; } = new();
    public string Reply { get; set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
        lock (Requests) Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), sent));
        var body = JsonSerializer.Serialize(new { choices = new[] { new { index = 0, message = new { role = "assistant", content = Reply } } } });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

public class HostedAiFactory : JobPilotFactory
{
    public FakeOpenAiHandler Api { get; } = new();

    protected override void ConfigureSettings(IWebHostBuilder builder)
    {
        builder.UseSetting("Ollama:BaseUrl", "https://ai.test/v1beta/openai/");
        builder.UseSetting("Ollama:ApiKey", "test-key");
        builder.UseSetting("Ollama:Model", "gemini-test");
        builder.UseSetting("Ollama:ReasoningEffort", "low");
    }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IResumeMatcher>();
        services.AddScoped<IResumeMatcher, OllamaResumeMatcher>();
        services.RemoveAll<ICoverLetterWriter>();
        services.AddScoped<ICoverLetterWriter, OllamaCoverLetterWriter>();
        services.AddHttpClient<OllamaClient>().ConfigurePrimaryHttpMessageHandler(() => Api);
    }
}

public class HostedAiTests(HostedAiFactory factory) : IClassFixture<HostedAiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [Fact]
    public async Task Matching_calls_chat_completions_with_the_key_and_a_json_schema()
    {
        // Wrapped in a code fence on purpose: some hosted models do that even when asked for JSON only.
        factory.Api.Reply = "```json\n" + """{"requirements":[{"name":"C#","mustHave":true,"status":"met"},{"name":"Azure","mustHave":false,"status":"missing"}],"suggestions":[],"summary":"Good fit."}""" + "\n```";
        var http = await factory.CreateSignedInClient();
        var app = (await (await http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("Maple Tech", "Junior .NET Developer", null, null, "C# and Azure, hosted posting", null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        var resume = (await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Resume", "C# projects"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        var match = (await (await http.PostAsJsonAsync($"/api/applications/{app.Id}/match", new MatchApplicationRequest(resume.Id), Json))
            .Content.ReadFromJsonAsync<MatchResultDto>(Json))!;

        Assert.Equal("hosted-ai", match.Provider);
        Assert.Contains("C#", match.MatchedSkills);
        Assert.Contains("Azure", match.MissingSkills);
        var (url, auth, body) = factory.Api.Requests.Last();
        Assert.Equal("https://ai.test/v1beta/openai/chat/completions", url.ToString());
        Assert.Equal("Bearer test-key", auth);
        Assert.Equal("gemini-test", body["model"]!.GetValue<string>());
        Assert.Equal("low", body["reasoning_effort"]!.GetValue<string>());
        Assert.Equal("json_schema", body["response_format"]!["type"]!.GetValue<string>());
        Assert.Equal("object", body["response_format"]!["json_schema"]!["schema"]!["type"]!.GetValue<string>());
        Assert.Null(body["stream"]);
        Assert.Null(body["models"]); // no fallbacks configured
    }

    [Fact]
    public void Fallback_models_are_sent_as_one_list_with_the_main_model_first()
    {
        var options = new OllamaOptions { Model = "a:free", FallbackModels = " b:free, openrouter/free ,a:free" };
        Assert.Equal(new[] { "a:free", "b:free", "openrouter/free" }, options.ModelList);
        Assert.Equal(new[] { "a:free" }, new OllamaOptions { Model = "a:free" }.ModelList);
    }

    [Fact]
    public async Task Cover_letters_are_plain_text_without_a_schema()
    {
        factory.Api.Reply = "Dear Hiring Manager,\n\nI am applying for the Junior Java Developer role at Maple Tech. In school I built a Java REST API with SQL storage and tests, and I would like to bring that to your team.\n\nSincerely,\nSaniya";
        var http = await factory.CreateSignedInClient();
        var app = (await (await http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("Maple Tech", "Junior Java Developer", null, null, "Java and SQL", null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        var resume = (await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Resume", "Built a Java REST API"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        var letter = (await (await http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(resume.Id, null, "Saniya"), Json))
            .Content.ReadFromJsonAsync<CoverLetterDto>(Json))!;

        Assert.Equal("hosted-ai", letter.Provider);
        Assert.Contains("Java REST API", letter.Text);
        Assert.Null(factory.Api.Requests.Last().Body["response_format"]);
    }
}

public class HostedAiFallbackFactory : HostedAiFactory
{
    protected override void ConfigureSettings(IWebHostBuilder builder)
    {
        base.ConfigureSettings(builder);
        builder.UseSetting("Ollama:FallbackModels", "backup-one:free,openrouter/free");
    }
}

public class HostedAiFallbackTests(HostedAiFallbackFactory factory) : IClassFixture<HostedAiFallbackFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [Fact]
    public async Task The_request_carries_the_fallback_list()
    {
        factory.Api.Reply = "Dear Hiring Manager,\n\nI am applying for the Junior Java Developer role at Maple Tech. In school I built a Java REST API with SQL storage and tests, and I would like to bring that to your team.\n\nSincerely,\nSaniya";
        var http = await factory.CreateSignedInClient();
        var app = (await (await http.PostAsJsonAsync("/api/applications",
            new CreateApplicationRequest("Maple Tech", "Junior Java Developer", null, null, "Java and SQL", null, null, null, null, null), Json))
            .Content.ReadFromJsonAsync<ApplicationDetail>(Json))!;
        var resume = (await (await http.PostAsJsonAsync("/api/resumes", new CreateResumeRequest("Resume", "Built a Java REST API"), Json))
            .Content.ReadFromJsonAsync<ResumeDto>(Json))!;

        await http.PostAsJsonAsync($"/api/applications/{app.Id}/cover-letter", new CoverLetterRequest(resume.Id, null, "Saniya"), Json);

        var models = factory.Api.Requests.Last().Body["models"]!.AsArray().Select(m => m!.GetValue<string>());
        Assert.Equal(new[] { "gemini-test", "backup-one:free", "openrouter/free" }, models);
    }
}
