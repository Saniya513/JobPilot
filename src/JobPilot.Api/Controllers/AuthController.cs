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
public class AuthController(JobPilotDbContext db, TokenService tokens, ICurrentUser currentUser, TimeProvider clock) : ControllerBase
{
    private static readonly PasswordHasher<User> Hasher = new();

    /// <summary>Create an account and get a token.</summary>
    [HttpPost("register")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email))
            return Conflict(new ProblemDetails { Title = "An account with this email already exists.", Status = 409 });

        var user = new User { Email = email, DisplayName = req.DisplayName.Trim(), CreatedAt = clock.GetUtcNow().UtcDateTime };
        user.PasswordHash = Hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return StatusCode(StatusCodes.Status201Created, Issue(user));
    }

    /// <summary>Sign in with email and password and get a token.</summary>
    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        // Same answer for "no such email" and "wrong password", so the API doesn't reveal which emails have accounts.
        if (user is null || Hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
            return Unauthorized(new ProblemDetails { Title = "Email or password is incorrect.", Status = 401 });

        return Issue(user);
    }

    /// <summary>The signed-in user.</summary>
    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me()
    {
        var user = await db.Users.FindAsync(currentUser.UserId);
        return user is null ? Unauthorized() : new UserDto(user.Id, user.Email, user.DisplayName);
    }

    private AuthResponse Issue(User user)
    {
        var (token, expires) = tokens.Create(user);
        return new AuthResponse(token, expires, new UserDto(user.Id, user.Email, user.DisplayName));
    }
}
