namespace JobPilot.Api.Models;

public class User
{
    public int Id { get; set; }
    public required string Email { get; set; }
    public required string DisplayName { get; set; }

    /// <summary>Salted, hashed password (ASP.NET Core Identity's PasswordHasher). The real password is never stored.</summary>
    public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
