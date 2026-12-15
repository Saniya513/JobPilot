using JobPilot.Api.Data;
using JobPilot.Api.Dtos;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace JobPilot.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(
    JobPilotDbContext db, AuthSessionService sessions, ICurrentUser currentUser, TimeProvider clock,
    IEmailSender email, AppOptions app, IWebHostEnvironment env, ILogger<AuthController> logger) : ControllerBase
{
    private static readonly PasswordHasher<User> Hasher = new();
    private static readonly TimeSpan ResetLinkLifetime = TimeSpan.FromHours(1);

    /// <summary>Create an account and get tokens.</summary>
    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists.", Status = 409 });

        var user = new User { Email = email, DisplayName = req.DisplayName.Trim(), CreatedAt = clock.GetUtcNow().UtcDateTime };
        user.PasswordHash = Hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, await sessions.IssueAsync(user, ct));
    }

    /// <summary>Sign in with email and password and get tokens.</summary>
    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        // Same answer for "no such email" and "wrong password", so the API doesn't reveal which emails have accounts.
        if (user is null || Hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
            return Unauthorized(new ProblemDetails { Title = "Email or password is incorrect.", Status = 401 });

        return await sessions.IssueAsync(user, ct);
    }

    /// <summary>Trade a refresh token for a new access token and refresh token. The old refresh token stops working.</summary>
    [HttpPost("refresh")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Refresh(RefreshRequest req, CancellationToken ct)
    {
        var result = await sessions.RefreshAsync(req.RefreshToken, ct);
        return result is null
            ? Unauthorized(new ProblemDetails { Title = "Your session has ended. Please sign in again.", Status = 401 })
            : result;
    }

    /// <summary>Sign out: the refresh token stops working. (The access token still works until it expires, at most 15 minutes.)</summary>
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(RefreshRequest req, CancellationToken ct)
    {
        await sessions.RevokeAsync(req.RefreshToken, ct);
        return NoContent();
    }

    /// <summary>
    /// Email a one-time link to reset the password. Always answers 202, whether or not the email has an account,
    /// so this can't be used to find out who uses JobPilot.
    /// </summary>
    [HttpPost("forgot-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest req, CancellationToken ct)
    {
        var accepted = Accepted(new { message = "If an account exists for that email, a reset link is on its way." });
        var address = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == address, ct);
        if (user is null) return accepted;

        // Never build the link from the request's Host header: an attacker could make it point to their own site
        // ("password reset poisoning"). Use the configured public URL; only fall back to the request in development.
        var baseUrl = app.PublicUrl.Length > 0 ? app.PublicUrl : env.IsDevelopment() ? $"{Request.Scheme}://{Request.Host}" : null;
        if (baseUrl is null)
        {
            logger.LogError("Password reset requested but App__PublicUrl is not set, so no link can be sent");
            return accepted;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        // Only the newest link works.
        await foreach (var old in db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAt == null).AsAsyncEnumerable().WithCancellation(ct))
            old.UsedAt = now;

        var token = SecureToken.New();
        db.PasswordResetTokens.Add(new PasswordResetToken { UserId = user.Id, TokenHash = SecureToken.Hash(token), CreatedAt = now, ExpiresAt = now + ResetLinkLifetime });
        await db.SaveChangesAsync(ct);

        // The token goes after "#", which browsers never send to servers, so it doesn't end up in access logs.
        var link = $"{baseUrl}/#reset-password={token}";
        try
        {
            await email.SendAsync(new EmailMessage(user.Email, "Reset your JobPilot password", $"""
                Hi {user.DisplayName},

                Someone (hopefully you) asked to reset your JobPilot password. Open this link within an hour to choose a new one:

                {link}

                If you didn't ask for this, you can ignore this email. Your password hasn't changed.
                """), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Couldn't send the password reset email");
        }
        return accepted;
    }

    /// <summary>Set a new password using the token from the reset link. Signs the user out on every device.</summary>
    [HttpPost("reset-password")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest req, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = SecureToken.Hash(req.Token.Trim());
        var reset = await db.PasswordResetTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (reset?.User is null || reset.UsedAt is not null || reset.ExpiresAt <= now)
            return BadRequest(new ProblemDetails { Title = "This reset link is invalid or has expired. Ask for a new one.", Status = 400 });

        reset.UsedAt = now;
        reset.User.PasswordHash = Hasher.HashPassword(reset.User, req.NewPassword);
        await db.SaveChangesAsync(ct);
        await sessions.RevokeAllAsync(reset.UserId, ct);
        return NoContent();
    }

    /// <summary>The signed-in user.</summary>
    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me()
    {
        var user = await db.Users.FindAsync(currentUser.UserId);
        return user is null ? Unauthorized() : new UserDto(user.Id, user.Email, user.DisplayName);
    }
}
