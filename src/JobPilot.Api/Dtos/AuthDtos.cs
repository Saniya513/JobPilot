using System.ComponentModel.DataAnnotations;

namespace JobPilot.Api.Dtos;

public record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MinLength(8), MaxLength(128)] string Password,
    [Required, MaxLength(100)] string DisplayName);

public record LoginRequest([Required] string Email, [Required] string Password);

public record UserDto(int Id, string Email, string DisplayName);

/// <summary>
/// Send <c>Token</c> on every request as the header <c>Authorization: Bearer {token}</c>. It expires after about 15 minutes;
/// then post <c>RefreshToken</c> to <c>/api/auth/refresh</c> to get a new pair. Each refresh token works once.
/// </summary>
public record AuthResponse(string Token, DateTime ExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt, UserDto User);

public record RefreshRequest([Required] string RefreshToken);

public record ForgotPasswordRequest([Required, EmailAddress, MaxLength(256)] string Email);

public record ResetPasswordRequest([Required] string Token, [Required, MinLength(8), MaxLength(128)] string NewPassword);
