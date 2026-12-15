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

/// <summary>
/// Runs the real API in memory, against a throwaway in-memory SQLite database.
/// Set the environment variable JOBPILOT_TEST_POSTGRES to a PostgreSQL connection string to run the same tests
/// against PostgreSQL instead (CI does both): each test class then gets its own new database, deleted afterwards.
/// </summary>
public class JobPilotFactory : WebApplicationFactory<Program>
{
    public static readonly string? PostgresServer = Environment.GetEnvironmentVariable("JOBPILOT_TEST_POSTGRES");

    // An in-memory SQLite database lives only as long as its connection is open.
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly string? _postgres;
    public TestClock Clock { get; } = new();

    /// <summary>Emails the app "sent" (password reset links).</summary>
    public FakeEmailSender Emails { get; } = new();

    public JobPilotFactory()
    {
        if (PostgresServer is null) _connection.Open();
        else _postgres = new Npgsql.NpgsqlConnectionStringBuilder(PostgresServer) { Database = $"jobpilot_test_{Guid.NewGuid():N}" }.ConnectionString;
    }

    /// <summary>Extra settings for a test class, e.g. a lower AI limit.</summary>
    protected virtual void ConfigureSettings(IWebHostBuilder builder) { }

    /// <summary>Extra service swaps for a test class, e.g. a fake Claude.</summary>
    protected virtual void ConfigureTestServices(IServiceCollection services) { }

    /// <summary>Pages the fake "internet" serves to the job importer, by URL.</summary>
    public Dictionary<string, string> WebPages { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:Key", "test-signing-key-test-signing-key-0123456789");
        builder.UseSetting("RateLimiting:AuthPerMinute", "10000");
        if (_postgres is not null)
        {
            // Goes through the app's own provider switch, so the PostgreSQL migrations are what create the tables.
            builder.UseSetting("Database:Provider", "Postgres");
            builder.UseSetting("ConnectionStrings:JobPilot", _postgres);
        }
        ConfigureSettings(builder);
        builder.ConfigureServices(services =>
        {
            if (_postgres is null)
            {
                services.RemoveAll<DbContextOptions<JobPilotDbContext>>();
                services.AddDbContext<JobPilotDbContext>(o => o.UseSqlite(_connection));
            }
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            // Never call a real AI API from tests.
            services.RemoveAll<IResumeMatcher>();
            services.AddScoped<IResumeMatcher, KeywordResumeMatcher>();
            services.RemoveAll<ICoverLetterWriter>();
            services.AddScoped<ICoverLetterWriter, TemplateCoverLetterWriter>();
            // Never call real websites from tests either.
            services.AddHttpClient<JobImporter>().ConfigurePrimaryHttpMessageHandler(() => new FakeWebHandler(WebPages));
            ConfigureTestServices(services);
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

    /// <summary>A database context outside any request, for checking what was saved.</summary>
    public T WithDb<T>(Func<JobPilotDbContext, T> query)
    {
        using var scope = Services.CreateScope();
        return query(scope.ServiceProvider.GetRequiredService<JobPilotDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _postgres is not null)
        {
            try { WithDb(db => db.Database.EnsureDeleted()); } catch { /* the server may already be gone */ }
        }
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}

public class FakeEmailSender : IEmailSender
{
    public List<EmailMessage> Sent { get; } = new();

    public Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        lock (Sent) Sent.Add(message);
        return Task.CompletedTask;
    }
}

public class FakeWebHandler(Dictionary<string, string> pages) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(pages.TryGetValue(request.RequestUri!.ToString(), out var html)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html") }
            : new HttpResponseMessage(HttpStatusCode.Forbidden));
}
