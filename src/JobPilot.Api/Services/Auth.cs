using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using JobPilot.Api.Models;
using Microsoft.IdentityModel.Tokens;

namespace JobPilot.Api.Services;

/// <summary>Who is making the current request. Null when nobody is signed in.</summary>
public interface ICurrentUser
{
    int? UserId { get; }
}

/// <summary>Reads the user id from the "sub" claim of the JWT that ASP.NET Core already validated.</summary>
public class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public int? UserId =>
        int.TryParse(accessor.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : null;
}

public class JwtOptions
{
    public const string Section = "Jwt";

    /// <summary>Secret used to sign tokens. At least 32 characters. Set it with the Jwt__Key environment variable in production.</summary>
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "JobPilot";
    public string Audience { get; set; } = "JobPilot";
    public int ExpiresHours { get; set; } = 24 * 7;

    public SymmetricSecurityKey SigningKey() => new(Encoding.UTF8.GetBytes(Key));
}

/// <summary>Creates the signed JWT a user gets after registering or logging in.</summary>
public class TokenService(JwtOptions options)
{
    public (string Token, DateTime ExpiresAt) Create(User user)
    {
        // Real time on purpose: the JWT middleware checks expiry against the real clock.
        var now = DateTime.UtcNow;
        var expires = now.AddHours(options.ExpiresHours);
        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Name, user.DisplayName),
            ],
            notBefore: now,
            expires: expires,
            signingCredentials: new SigningCredentials(options.SigningKey(), SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}
