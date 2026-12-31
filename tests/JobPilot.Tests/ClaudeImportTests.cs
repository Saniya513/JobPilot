using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobPilot.Tests;

public class ClaudeJobPageExtractorTests
{
    private static (ClaudeJobPageExtractor, FakeClaudeHandler) Create(string reply)
    {
        var fake = new FakeClaudeHandler { ReplyText = reply };
        return (new ClaudeJobPageExtractor(fake.CreateClient(), new MatchingOptions(), NullLogger<ClaudeJobPageExtractor>.Instance), fake);
    }

    [Fact]
    public async Task Reads_the_fields_and_treats_blanks_as_missing()
    {
        var (extractor, fake) = Create("""
            {"isJobPosting": true, "company": "Maple Bank", "position": "Junior Developer", "location": "",
             "jobDescription": "Build APIs in C#.", "salaryMin": 60000, "salaryMax": 0}
            """);

        var job = await extractor.ExtractAsync("Junior Developer at Maple Bank ...", "https://example.com/job");

        Assert.NotNull(job);
        Assert.Equal("Maple Bank", job.Company);
        Assert.Equal("Junior Developer", job.Position);
        Assert.Null(job.Location);
        Assert.Equal(60000m, job.SalaryMin);
        Assert.Null(job.SalaryMax);

        var request = fake.Requests.Single();
        Assert.Equal("json_schema", (string?)request["output_config"]?["format"]?["type"]);
        Assert.Contains("<page_text>", (string?)request["messages"]?[0]?["content"]);
    }

    [Fact]
    public async Task Pages_that_are_not_job_postings_give_nothing()
    {
        var (extractor, _) = Create("""{"isJobPosting": false, "company": "", "position": "", "location": "", "jobDescription": "", "salaryMin": 0, "salaryMax": 0}""");
        Assert.Null(await extractor.ExtractAsync("Sign in to continue", "https://example.com/login"));
    }

    [Fact]
    public async Task Api_errors_give_nothing_instead_of_failing()
    {
        var (extractor, fake) = Create("");
        fake.Status = HttpStatusCode.InternalServerError;
        Assert.Null(await extractor.ExtractAsync("text", "https://example.com/job"));
    }
}

public class FakeExtractor : IJobPageExtractor
{
    public List<string> Pages { get; } = new();
    public ExtractedJob? Answer { get; set; }

    public Task<ExtractedJob?> ExtractAsync(string pageText, string url, CancellationToken ct = default)
    {
        lock (Pages) Pages.Add(pageText);
        return Task.FromResult(Answer);
    }
}

public class ClaudeImportFactory : JobPilotFactory
{
    public FakeExtractor Extractor { get; } = new();

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IJobPageExtractor>();
        services.AddSingleton<IJobPageExtractor>(Extractor);
    }
}

public class ClaudeImportTests(ClaudeImportFactory factory) : IClassFixture<ClaudeImportFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string PlainPage = $"""
        <html><head><title>Careers | Northwind</title><script>var tracking = "do not send";</script><style>body{"{"}color:red{"}"}</style></head>
        <body><nav>Home Jobs About</nav><h1>Backend Developer</h1><p>Northwind is hiring a backend developer in Toronto.</p>
        <ul><li>Build REST APIs with C# and ASP.NET Core</li><li>Work with PostgreSQL</li></ul>
        <p>{string.Concat(Enumerable.Repeat("We value curiosity and teamwork. ", 8))}</p></body></html>
        """;

    [Fact]
    public async Task Pages_without_structured_data_are_read_by_Claude()
    {
        factory.WebPages["https://northwind.example.com/jobs/7"] = PlainPage;
        factory.Extractor.Answer = new ExtractedJob(true, "Northwind", "Backend Developer", "Toronto, ON",
            "• Build REST APIs with C# and ASP.NET Core\n• Work with PostgreSQL", 70000, 90000);
        var http = await factory.CreateSignedInClient();

        var job = (await (await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest("https://northwind.example.com/jobs/7")))
            .Content.ReadFromJsonAsync<ImportedJob>(Json))!;

        Assert.Equal("claude", job.Source);
        Assert.Equal("Northwind", job.Company);
        Assert.Equal("Toronto, ON", job.Location);
        Assert.Equal(90000m, job.SalaryMax);

        // Claude gets the visible text only, not scripts or styles.
        string sent;
        lock (factory.Extractor.Pages) sent = factory.Extractor.Pages.Last();
        Assert.Contains("Build REST APIs with C# and ASP.NET Core", sent);
        Assert.DoesNotContain("do not send", sent);
        Assert.DoesNotContain("color:red", sent);
    }

    [Fact]
    public async Task Without_an_answer_from_Claude_the_meta_tags_are_used()
    {
        factory.WebPages["https://northwind.example.com/jobs/8"] = PlainPage.Replace("Careers | Northwind", "Backend Developer at Northwind | Careers");
        var http = await factory.CreateSignedInClient();
        var saved = factory.Extractor.Answer;
        factory.Extractor.Answer = null;
        try
        {
            var job = (await (await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest("https://northwind.example.com/jobs/8")))
                .Content.ReadFromJsonAsync<ImportedJob>(Json))!;
            Assert.Equal("meta", job.Source);
            Assert.Equal("Backend Developer", job.Position);
            Assert.Equal("Northwind", job.Company);
        }
        finally { factory.Extractor.Answer = saved; }
    }

    [Fact]
    public async Task A_page_heading_alone_is_not_taken_as_the_job_title()
    {
        factory.WebPages["https://northwind.example.com/jobs/10"] = PlainPage;
        var http = await factory.CreateSignedInClient();
        var saved = factory.Extractor.Answer;
        factory.Extractor.Answer = null;
        try
        {
            var res = await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest("https://northwind.example.com/jobs/10"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        }
        finally { factory.Extractor.Answer = saved; }
    }

    [Fact]
    public async Task Pages_with_structured_data_never_call_Claude()
    {
        factory.WebPages["https://northwind.example.com/jobs/9"] =
            """<script type="application/ld+json">{"@type":"JobPosting","title":"QA Analyst","hiringOrganization":{"name":"Northwind"}}</script>""";
        var http = await factory.CreateSignedInClient();
        int before;
        lock (factory.Extractor.Pages) before = factory.Extractor.Pages.Count;

        var job = (await (await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest("https://northwind.example.com/jobs/9")))
            .Content.ReadFromJsonAsync<ImportedJob>(Json))!;

        Assert.Equal("json-ld", job.Source);
        lock (factory.Extractor.Pages) Assert.Equal(before, factory.Extractor.Pages.Count);
    }
}
