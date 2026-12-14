using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JobPilot.Api.Controllers;
using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobPilot.Tests;

public class FixedUser(int? id) : ICurrentUser
{
    public int? UserId { get; set; } = id;
}

/// <summary>The AI cache and the daily limit, tested directly against an in-memory SQLite database.</summary>
public sealed class AiBudgetTests : IDisposable
{
    private const string MatchJson = """{"score": 80, "matchedSkills": ["C#"], "missingSkills": [], "suggestions": [], "summary": "Good."}""";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly TestClock _clock = new();
    private readonly FakeClaudeHandler _claude = new() { ReplyText = MatchJson };
    private readonly FixedUser _user = new(null);
    private readonly JobPilotDbContext _db;

    public AiBudgetTests()
    {
        _connection.Open();
        _db = new JobPilotDbContext(new DbContextOptionsBuilder<JobPilotDbContext>().UseSqlite(_connection).Options, _user);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(new User { Email = "a@example.com", DisplayName = "A" }, new User { Email = "b@example.com", DisplayName = "B" });
        _db.SaveChanges();
        _user.UserId = _db.Users.First().Id;
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private AiUsageLimiter Limiter(int limit) => new(_db, _user, new AiOptions { DailyLimitPerUser = limit }, _clock);

    private BudgetedResumeMatcher Matcher(int limit = 50) => new(
        new ClaudeResumeMatcher(_claude.CreateClient(), new MatchingOptions(), NullLogger<ClaudeResumeMatcher>.Instance),
        new AiResultCache(_db, _clock, NullLogger<AiResultCache>.Instance), Limiter(limit), new MatchingOptions());

    [Fact]
    public async Task Same_resume_and_job_are_only_sent_to_Claude_once()
    {
        var matcher = Matcher();
        var first = await matcher.AnalyzeAsync("C# resume", "C# job");
        var second = await matcher.AnalyzeAsync("C# resume", "C# job");

        Assert.Single(_claude.Requests);
        Assert.Equal((80, "Good.", "claude"), (second.Score, second.Summary, second.Provider));
        Assert.Equal(first.MatchedSkills, second.MatchedSkills);
        Assert.Equal(1, _db.AiUsage.Single().Count); // the saved answer didn't count toward the limit

        await matcher.AnalyzeAsync("C# resume", "A different job");
        Assert.Equal(2, _claude.Requests.Count);
    }

    [Fact]
    public async Task Failed_calls_are_not_cached()
    {
        var matcher = Matcher();
        _claude.Status = HttpStatusCode.InternalServerError;
        Assert.Equal(KeywordResumeMatcher.ProviderName, (await matcher.AnalyzeAsync("C#", "C# job")).Provider);

        _claude.Status = HttpStatusCode.OK;
        Assert.Equal(ClaudeResumeMatcher.ProviderName, (await matcher.AnalyzeAsync("C#", "C# job")).Provider);
        Assert.Equal(2, _claude.Requests.Count);
    }

    [Fact]
    public void Cache_key_changes_with_every_input()
    {
        var key = AiResultCache.Key("match", "m", "ab", "c");
        Assert.NotEqual(key, AiResultCache.Key("match", "m", "a", "bc"));
        Assert.NotEqual(key, AiResultCache.Key("match", "other-model", "ab", "c"));
        Assert.Equal(key, AiResultCache.Key("match", "m", "ab", "c"));
    }

    [Fact]
    public async Task Daily_limit_stops_the_next_call_and_resets_the_next_day()
    {
        var limiter = Limiter(2);
        await limiter.ConsumeAsync();
        await limiter.ConsumeAsync();
        var ex = await Assert.ThrowsAsync<AiLimitReachedException>(() => limiter.ConsumeAsync());
        Assert.Equal(2, ex.Limit);

        // Another user has their own allowance.
        var bob = _user.UserId!.Value;
        _user.UserId = _db.Users.Single(u => u.Email == "b@example.com").Id;
        await limiter.ConsumeAsync();
        _user.UserId = bob;

        _clock.Now = _clock.Now.AddDays(1);
        await limiter.ConsumeAsync();
        var (used, limit, resetsAt) = await limiter.GetTodayAsync();
        Assert.Equal((1, 2), (used, limit));
        Assert.Equal(DateOnly.FromDateTime(_clock.Now.UtcDateTime).AddDays(1).ToDateTime(TimeOnly.MinValue), resetsAt);
    }

    [Fact]
    public async Task Limit_of_zero_means_unlimited()
    {
        var limiter = Limiter(0);
        for (var i = 0; i < 5; i++) await limiter.ConsumeAsync();
        Assert.Empty(_db.AiUsage);
    }

    [Fact]
    public async Task Cached_answers_are_still_served_after_the_limit_is_reached()
    {
        var matcher = Matcher(limit: 1);
        await matcher.AnalyzeAsync("C#", "C# job");
        await Assert.ThrowsAsync<AiLimitReachedException>(() => matcher.AnalyzeAsync("C#", "Another job"));
        Assert.Equal(80, (await matcher.AnalyzeAsync("C#", "C# job")).Score);
    }
}

/// <summary>The whole app with a fake Claude behind it and a limit of 2 AI calls a day.</summary>
public class AiLimitFactory : JobPilotFactory
{
    public FakeClaudeHandler Claude { get; } = new()
    {
        ReplyText = """{"score": 75, "matchedSkills": ["C#"], "missingSkills": ["Azure"], "suggestions": [], "summary": "Fits."}""",
    };

    protected override void ConfigureSettings(IWebHostBuilder builder) => builder.UseSetting("Ai:DailyLimitPerUser", "2");

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.AddSingleton(Claude.CreateClient());
        services.AddScoped<ClaudeResumeMatcher>();
        services.RemoveAll<IResumeMatcher>();
        services.AddScoped<IResumeMatcher, BudgetedResumeMatcher>();
    }
}

public class AiLimitApiTests(AiLimitFactory factory) : IClassFixture<AiLimitFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Over_the_limit_the_API_answers_429_and_usage_shows_why()
    {
        var http = await factory.CreateSignedInClient();
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/api/match", new QuickMatchRequest("C#", "Job one"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/api/match", new QuickMatchRequest("C#", "Job two"))).StatusCode);
        // A repeat is answered from the cache, so it still works.
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync("/api/match", new QuickMatchRequest("C#", "Job one"))).StatusCode);

        var blocked = await http.PostAsJsonAsync("/api/match", new QuickMatchRequest("C#", "Job three"));
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("resets at midnight", await blocked.Content.ReadAsStringAsync());

        var usage = (await http.GetFromJsonAsync<AiUsageDto>("/api/ai/usage", Json))!;
        Assert.Equal(2, usage.Used);
        Assert.Equal(2, usage.Limit);
        Assert.True(usage.AiEnabled);

        // Someone else isn't affected.
        var other = await factory.CreateSignedInClient();
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync("/api/match", new QuickMatchRequest("C#", "Job three"))).StatusCode);
    }
}
