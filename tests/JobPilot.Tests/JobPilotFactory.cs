using JobPilot.Api.Data;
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

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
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
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}
