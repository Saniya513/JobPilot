namespace JobPilot.Api.Models;

public class Resume
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Content { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
