using System.Text.Json;
using JobPilot.Api.Data;
using JobPilot.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Services;

public class AiOptions
{
    public const string Section = "Ai";

    /// <summary>Most Claude calls one user can make per day (UTC). 0 or less turns the limit off.</summary>
    public int DailyLimitPerUser { get; set; } = 50;
}

public class AiLimitReachedException(int limit)
    : Exception($"You've used all {limit} AI requests for today. The limit resets at midnight UTC.")
{
    public int Limit { get; } = limit;
}

/// <summary>
/// Saves Claude's answers in the database, keyed by a hash of the question. The same resume and job
/// (or the same job page) are only ever sent to Claude once; after that the saved answer is returned for free.
/// </summary>
public class AiResultCache(JobPilotDbContext db, TimeProvider clock, ILogger<AiResultCache> logger)
{
    /// <summary>A key that changes if the task, the model or any input changes.</summary>
    public static string Key(string kind, string model, params string[] inputs) =>
        // Each part is prefixed with its length so ("ab","c") and ("a","bc") can't produce the same key.
        SecureToken.Hash(string.Join("|", new[] { kind, model }.Concat(inputs).Select(s => $"{s.Length}:{s}")));

    public async Task<T?> GetAsync<T>(string key, CancellationToken ct = default) where T : class
    {
        var json = await db.AiCache.AsNoTracking().Where(c => c.Key == key).Select(c => c.ResultJson).FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<T>(json);
    }

    public async Task SetAsync<T>(string key, string kind, T value, CancellationToken ct = default)
    {
        var entry = new AiCacheEntry { Key = key, Kind = kind, ResultJson = JsonSerializer.Serialize(value), CreatedAt = clock.GetUtcNow().UtcDateTime };
        db.AiCache.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Two identical requests at the same moment: the other one saved it first, which is fine.
            logger.LogDebug(ex, "AI cache entry {Key} already saved", key);
        }
        finally
        {
            db.Entry(entry).State = EntityState.Detached;
        }
    }
}

/// <summary>Counts each user's Claude calls per day and refuses more than <see cref="AiOptions.DailyLimitPerUser"/>.</summary>
public class AiUsageLimiter(JobPilotDbContext db, ICurrentUser currentUser, AiOptions options, TimeProvider clock)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>Uses one of today's AI calls, or throws <see cref="AiLimitReachedException"/> if none are left.</summary>
    public async Task ConsumeAsync(CancellationToken ct = default)
    {
        if (currentUser.UserId is not int userId || options.DailyLimitPerUser <= 0) return;
        var limit = options.DailyLimitPerUser;
        var day = Today;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            // One UPDATE ... WHERE Count < limit: the database checks and increments in one step,
            // so two requests at the same moment can't both squeeze past the limit.
            var updated = await db.AiUsage.Where(u => u.UserId == userId && u.Day == day && u.Count < limit)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Count, u => u.Count + 1), ct);
            if (updated == 1) return;
            if (await db.AiUsage.AnyAsync(u => u.UserId == userId && u.Day == day, ct)) throw new AiLimitReachedException(limit);

            // First call today: create the row.
            var row = new AiUsage { UserId = userId, Day = day, Count = 1 };
            db.AiUsage.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException)
            {
                // Another request created today's row first; go round once more and increment it.
            }
            finally
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }
        throw new AiLimitReachedException(limit);
    }

    public async Task<(int Used, int Limit, DateTime ResetsAt)> GetTodayAsync(CancellationToken ct = default)
    {
        var day = Today;
        var used = currentUser.UserId is int userId
            ? await db.AiUsage.Where(u => u.UserId == userId && u.Day == day).Select(u => u.Count).FirstOrDefaultAsync(ct)
            : 0;
        return (used, options.DailyLimitPerUser, day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
    }
}

/// <summary>
/// Wraps the Claude matcher: answers from the cache when it can, and counts toward the daily limit when it can't.
/// Only real Claude answers are saved, so a temporary failure (keyword fallback) is retried next time.
/// </summary>
public class BudgetedResumeMatcher(ClaudeResumeMatcher inner, AiResultCache cache, AiUsageLimiter limiter, MatchingOptions options) : IResumeMatcher
{
    public async Task<MatchAnalysis> AnalyzeAsync(string resumeText, string jobDescription, CancellationToken ct = default)
    {
        var key = AiResultCache.Key("match", options.Model, resumeText, jobDescription);
        if (await cache.GetAsync<MatchAnalysis>(key, ct) is { } saved) return saved;

        await limiter.ConsumeAsync(ct);
        var result = await inner.AnalyzeAsync(resumeText, jobDescription, ct);
        if (result.Provider == ClaudeResumeMatcher.ProviderName) await cache.SetAsync(key, "match", result, ct);
        return result;
    }
}

/// <summary>
/// Cover letters aren't cached (asking again should give a fresh draft), but each one counts toward the daily limit.
/// </summary>
public class BudgetedCoverLetterWriter(ClaudeCoverLetterWriter inner, AiUsageLimiter limiter) : ICoverLetterWriter
{
    public async Task<CoverLetterDraft> DraftAsync(CoverLetterInput input, CancellationToken ct = default)
    {
        await limiter.ConsumeAsync(ct);
        return await inner.DraftAsync(input, ct);
    }
}

/// <summary>Job page reading: cached by page text, counts toward the limit, and quietly skipped when the limit is reached.</summary>
public class BudgetedJobPageExtractor(ClaudeJobPageExtractor inner, AiResultCache cache, AiUsageLimiter limiter, MatchingOptions options) : IJobPageExtractor
{
    public async Task<ExtractedJob?> ExtractAsync(string pageText, string url, CancellationToken ct = default)
    {
        var key = AiResultCache.Key("job-import", options.Model, pageText);
        if (await cache.GetAsync<ExtractedJob>(key, ct) is { } saved) return saved;

        try
        {
            await limiter.ConsumeAsync(ct);
        }
        catch (AiLimitReachedException)
        {
            return null; // the importer falls back to what the page's meta tags say
        }
        var result = await inner.ExtractAsync(pageText, url, ct);
        if (result is not null) await cache.SetAsync(key, "job-import", result, ct);
        return result;
    }
}
