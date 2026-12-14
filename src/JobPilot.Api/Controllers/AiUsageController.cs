using JobPilot.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobPilot.Api.Controllers;

public record AiUsageDto(int Used, int Limit, DateTime ResetsAt, bool AiEnabled);

[ApiController]
[Authorize]
public class AiUsageController(AiUsageLimiter limiter, IResumeMatcher matcher) : ControllerBase
{
    /// <summary>How many AI requests you've used today and how many you have. Limit 0 means unlimited.</summary>
    [HttpGet("api/ai/usage")]
    public async Task<AiUsageDto> Usage(CancellationToken ct)
    {
        var (used, limit, resetsAt) = await limiter.GetTodayAsync(ct);
        return new AiUsageDto(used, limit, resetsAt, matcher is BudgetedResumeMatcher);
    }
}
