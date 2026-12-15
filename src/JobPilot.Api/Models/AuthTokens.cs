namespace JobPilot.Api.Models;

/// <summary>
/// A long-lived token that can be traded for a new short-lived access token (JWT).
/// Only a SHA-256 hash is stored, so a leaked database can't be used to sign in.
/// Each refresh token works once: using it revokes it and issues a new one ("rotation").
/// </summary>
public class RefreshToken
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }

    /// <summary>SHA-256 of the token, hex encoded. The token itself is only ever given to the client.</summary>
    public required string TokenHash { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }

    /// <summary>Set when the token was used, signed out, or revoked because of a suspected theft.</summary>
    public DateTime? RevokedAt { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}

/// <summary>A one-time "reset your password" link. Like refresh tokens, only the hash is stored.</summary>
public class PasswordResetToken
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }

    public required string TokenHash { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }

    /// <summary>Set once the link was used (or replaced by a newer link), so it can't be used again.</summary>
    public DateTime? UsedAt { get; set; }
}
