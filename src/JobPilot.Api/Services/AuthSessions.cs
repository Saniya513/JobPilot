using System.Security.Cryptography;
using System.Text;
using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Services;

/// <summary>Random, unguessable tokens for refresh tokens and password reset links, and the hashes we store instead.</summary>
public static class SecureToken
{
    /// <summary>32 random bytes (256 bits), URL-safe base64.</summary>
    public static string New() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>SHA-256, hex. A fast hash is fine here because the token is random, unlike a password.</summary>
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Signing in gives two tokens: a short-lived access token (JWT, 15 minutes) and a long-lived refresh token (30 days).
/// When the access token expires, the client trades the refresh token for a fresh pair. Each refresh token works once
/// ("rotation"); if an already-used one shows up again, someone copied it, so all of that user's sessions are ended.
/// </summary>
public class AuthSessionService(JobPilotDbContext db, TokenService tokens, JwtOptions options, TimeProvider clock, ILogger<AuthSessionService> logger)
{
    /// <summary>Creates an access token and a new refresh token for this user and saves the refresh token.</summary>
    public async Task<AuthResponse> IssueAsync(User user, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var refresh = SecureToken.New();
        var refreshExpires = now.AddDays(options.RefreshTokenDays);
        db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, TokenHash = SecureToken.Hash(refresh), CreatedAt = now, ExpiresAt = refreshExpires });
        await db.SaveChangesAsync(ct);

        var (access, accessExpires) = tokens.Create(user);
        return new AuthResponse(access, accessExpires, refresh, refreshExpires, new UserDto(user.Id, user.Email, user.DisplayName));
    }

    /// <summary>Trades a refresh token for a new access token and refresh token. Null if the token isn't valid.</summary>
    public async Task<AuthResponse?> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.TokenHash == SecureToken.Hash(refreshToken), ct);
        if (stored?.User is null) return null;

        if (stored.RevokedAt is not null)
        {
            // A used token came back: either the client has a bug, or someone stole it. Be safe and sign this user out everywhere.
            logger.LogWarning("Refresh token reuse for user {UserId}; revoking all of their sessions", stored.UserId);
            await RevokeAllAsync(stored.UserId, ct);
            return null;
        }
        if (stored.ExpiresAt <= now) return null;

        stored.RevokedAt = now;
        return await IssueAsync(stored.User, ct);
    }

    /// <summary>Signs out one session. Unknown tokens are ignored.</summary>
    public async Task RevokeAsync(string refreshToken, CancellationToken ct = default)
    {
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == SecureToken.Hash(refreshToken), ct);
        if (stored is { RevokedAt: null })
        {
            stored.RevokedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Signs a user out on every device (after a password reset, or a stolen token).</summary>
    public async Task RevokeAllAsync(int userId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var active = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in active) t.RevokedAt = now;
        await db.SaveChangesAsync(ct);
    }
}
