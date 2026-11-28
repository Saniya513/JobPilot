using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobPilot.Tests;

/// <summary>A clock tests can set, so "overdue" and "upcoming" are predictable.</summary>
public class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Runs the real API in memory, against a throwaway in-memory SQLite database.</summary>
public class JobPilotFactory : WebApplicationFactory<Program>
{
    // An in-memory SQLite database lives only as long as its connection is open.
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    public TestClock Clock { get; } = new();

    public JobPilotFactory() => _connection.Open();

    /// <summary>Pages the fake "internet" serves to the job importer, by URL.</summary>
    public Dictionary<string, string> WebPages { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:Key", "test-signing-key-test-signing-key-0123456789");
        builder.UseSetting("RateLimiting:AuthPerMinute", "10000");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<JobPilotDbContext>>();
            services.AddDbContext<JobPilotDbContext>(o => o.UseSqlite(_connection));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            // Never call a real AI API from tests.
            services.RemoveAll<IResumeMatcher>();
            services.AddScoped<IResumeMatcher, KeywordResumeMatcher>();
            services.RemoveAll<ICoverLetterWriter>();
            services.AddScoped<ICoverLetterWriter, TemplateCoverLetterWriter>();
            // Never call real websites from tests either.
            services.AddHttpClient<JobImporter>().ConfigurePrimaryHttpMessageHandler(() => new FakeWebHandler(WebPages));
        });
    }

    /// <summary>Registers a new user and returns an HttpClient that sends their token on every request.</summary>
    public async Task<HttpClient> CreateSignedInClient(string? name = null)
    {
        var http = CreateClient();
        var email = $"{name ?? "user"}-{Guid.NewGuid():N}@example.com";
        var res = await http.PostAsJsonAsync("/api/auth/register", new RegisterRequest(email, "Password123!", name ?? "Test User"));
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return http;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}

public class FakeWebHandler(Dictionary<string, string> pages) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(pages.TryGetValue(request.RequestUri!.ToString(), out var html)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html") }
            : new HttpResponseMessage(HttpStatusCode.Forbidden));
}
