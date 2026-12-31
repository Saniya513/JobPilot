using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;

namespace JobPilot.Tests;

public class JobPostingParserTests
{
    [Fact]
    public void Reads_a_schema_org_JobPosting()
    {
        const string html = """
            <html><head>
            <script type="application/ld+json">{"@context":"https://schema.org","@type":"Organization","name":"Not this"}</script>
            <script type="application/ld+json">
            {"@context":"https://schema.org","@graph":[{"@type":"JobPosting",
              "title":"Junior .NET Developer",
              "hiringOrganization":{"@type":"Organization","name":"Maple Bank"},
              "jobLocation":{"@type":"Place","address":{"addressLocality":"Toronto","addressRegion":"ON","addressCountry":"CA"}},
              "description":"&lt;p&gt;Build APIs in &lt;b&gt;C#&lt;/b&gt;.&lt;/p&gt;&lt;ul&gt;&lt;li&gt;ASP.NET Core&lt;/li&gt;&lt;li&gt;SQL&lt;/li&gt;&lt;/ul&gt;",
              "baseSalary":{"@type":"MonetaryAmount","currency":"CAD","value":{"@type":"QuantitativeValue","minValue":65000,"maxValue":"80000","unitText":"YEAR"}}}]}
            </script></head><body></body></html>
            """;

        var job = JobPostingParser.Parse(html, "https://jobs.example.com/1");

        Assert.Equal("json-ld", job.Source);
        Assert.Equal("Maple Bank", job.Company);
        Assert.Equal("Junior .NET Developer", job.Position);
        Assert.Equal("Toronto, ON", job.Location);
        Assert.Equal(65000m, job.SalaryMin);
        Assert.Equal(80000m, job.SalaryMax);
        Assert.Equal("Build APIs in C#.\n\n• ASP.NET Core\n• SQL", job.JobDescription);
    }

    [Theory]
    [InlineData("BMOPLACE", "Our team in Toronto builds payment APIs.", "ON")]
    [InlineData("TORONTO", "Our team in Toronto builds payment APIs.", "Toronto, ON")]
    [InlineData("Mississauga", "Hybrid role.", "Mississauga, ON")]
    public void Office_codes_are_not_shown_as_the_city(string locality, string description, string expected)
    {
        var html = """<script type="application/ld+json">{"@type":"JobPosting","title":"Dev","hiringOrganization":"BMO","description":"DESC","""
            + """ "jobLocation":{"@type":"Place","address":{"addressLocality":"CITY","addressRegion":"ON","addressCountry":"CA"}}}</script>""";
        html = html.Replace("DESC", description).Replace("CITY", locality);
        var job = JobPostingParser.Parse(html, "https://x.example/");
        Assert.Equal(expected, job.Location);
    }

    [Theory]
    [InlineData("https://jobs.dayforcehcm.com/en-US/gnghcm/CANDIDATEPORTAL/jobs/123", "Job Details", null, null)]
    [InlineData("08763 Citi Canada Technology Services ULC", "Junior (Java) Developer", "Citi Canada Technology Services ULC", "Junior (Java) Developer")]
    [InlineData("jobs.example.com/careers/42", "Careers", null, null)]
    [InlineData("Booking.com", "Software Engineer", "Booking.com", "Software Engineer")]
    [InlineData("3M Canada", "Data Analyst", "3M Canada", "Data Analyst")]
    [InlineData("Serco NA", "Junior Application Developer-Hybrid-Toronto in Toronto, Ontario, CA, M2N 7E6", "Serco NA", "Junior Application Developer-Hybrid-Toronto")]
    [InlineData("Acme", "Developer in Waterloo, ON", "Acme", "Developer")]
    [InlineData("Acme", "Software Engineer in Test", "Acme", "Software Engineer in Test")]
    [InlineData("Acme", "Specialist in Payments, Risk and Fraud", "Acme", "Specialist in Payments, Risk and Fraud")]
    public void Values_that_are_not_a_company_or_role_are_left_empty(string company, string position, string? expectedCompany, string? expectedPosition)
    {
        var job = JobPostingParser.Tidy(new ImportedJob(company, position, "Etobicoke,ON", null, null, null, "https://x.example/", "meta"));
        Assert.Equal(expectedCompany, job.Company);
        Assert.Equal(expectedPosition, job.Position);
        Assert.Equal("Etobicoke, ON", job.Location);
    }

    [Fact]
    public void Remote_jobs_say_Remote()
    {
        const string html = """<script type="application/ld+json">{"@type":"JobPosting","title":"Dev","jobLocationType":"TELECOMMUTE","hiringOrganization":"Acme"}</script>""";
        var job = JobPostingParser.Parse(html, "https://x.example/");
        Assert.Equal("Remote", job.Location);
        Assert.Equal("Acme", job.Company);
    }

    [Fact]
    public void Falls_back_to_meta_tags_when_there_is_no_JSON_LD()
    {
        const string html = """
            <html><head><title>Backend Developer at Northwind | Careers</title>
            <meta name="description" content="Join Northwind's team building C# services.">
            </head></html>
            """;

        var job = JobPostingParser.Parse(html, "https://northwind.example/jobs/9");

        Assert.Equal("meta", job.Source);
        Assert.Equal("Backend Developer", job.Position);
        Assert.Equal("Northwind", job.Company);
        Assert.Equal("Join Northwind's team building C# services.", job.JobDescription);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("169.254.169.254", false)] // cloud metadata service
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Only_public_addresses_are_allowed(string ip, bool allowed) =>
        Assert.Equal(allowed, JobImporter.IsPublic(IPAddress.Parse(ip)));
}

public class ImportEndpointTests(JobPilotFactory factory) : IClassFixture<JobPilotFactory>
{
    [Fact]
    public async Task Import_returns_the_posting_details_without_saving()
    {
        factory.WebPages["https://careers.example.com/jobs/42"] = """
            <script type="application/ld+json">{"@type":"JobPosting","title":"Software Developer","hiringOrganization":{"name":"Example Inc"},"description":"Work with React and C#."}</script>
            """;
        var http = await factory.CreateSignedInClient();

        var res = await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest("https://careers.example.com/jobs/42"));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var job = (await res.Content.ReadFromJsonAsync<ImportedJob>(new JsonSerializerOptions(JsonSerializerDefaults.Web)))!;
        Assert.Equal("Example Inc", job.Company);
        Assert.Equal("Software Developer", job.Position);
        Assert.Equal("Work with React and C#.", job.JobDescription);
        Assert.Empty((await http.GetFromJsonAsync<List<ApplicationSummary>>("/api/applications"))!);
    }

    [Theory]
    [InlineData("https://blocked.example.com/job")] // site refuses (403)
    [InlineData("ftp://example.com/job")]
    [InlineData("not a url")]
    public async Task Import_explains_when_it_cannot_read_the_page(string url)
    {
        var http = await factory.CreateSignedInClient();
        var res = await http.PostAsJsonAsync("/api/applications/import", new ImportJobRequest(url));
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
    }

    [Fact]
    public async Task Real_importer_refuses_to_connect_to_localhost()
    {
        // The production handler, not the fake one: SSRF protection must stop requests to the server's own network.
        using var handler = new SocketsHttpHandler { ConnectCallback = JobImporter.ConnectToPublicAddressOnly };
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://localhost:5080/"));
    }
}
