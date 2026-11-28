using System.ComponentModel.DataAnnotations;

namespace JobPilot.Api.Dtos;

public record RegisterRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MinLength(8), MaxLength(128)] string Password,
    [Required, MaxLength(100)] string DisplayName);

public record LoginRequest([Required] string Email, [Required] string Password);

public record UserDto(int Id, string Email, string DisplayName);

/// <summary>Send the token on every request as the header <c>Authorization: Bearer {token}</c>.</summary>
public record AuthResponse(string Token, DateTime ExpiresAt, UserDto User);
