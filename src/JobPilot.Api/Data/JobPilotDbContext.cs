using System.Text.Json;
using JobPilot.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace JobPilot.Api.Data;

public class JobPilotDbContext(DbContextOptions<JobPilotDbContext> options) : DbContext(options)
{
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<StageEvent> StageEvents => Set<StageEvent>();
    public DbSet<FollowUp> FollowUps => Set<FollowUp>();
    public DbSet<Resume> Resumes => Set<Resume>();
    public DbSet<MatchResult> MatchResults => Set<MatchResult>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<JobApplication>(e =>
        {
            e.Property(a => a.Company).HasMaxLength(200);
            e.Property(a => a.Position).HasMaxLength(200);
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(a => a.Status);
            e.HasMany(a => a.StageHistory).WithOne(s => s.JobApplication!).HasForeignKey(s => s.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(a => a.FollowUps).WithOne(f => f.JobApplication!).HasForeignKey(f => f.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(a => a.Matches).WithOne(m => m.JobApplication).HasForeignKey(m => m.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<StageEvent>(e =>
        {
            e.Property(s => s.FromStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.ToStatus).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<FollowUp>(e =>
        {
            e.Property(f => f.Title).HasMaxLength(200);
            e.HasIndex(f => new { f.IsCompleted, f.DueAt });
        });

        b.Entity<MatchResult>(e =>
        {
            e.HasOne(m => m.Resume).WithMany().HasForeignKey(m => m.ResumeId).OnDelete(DeleteBehavior.SetNull);
            e.Property(m => m.MatchedSkills).HasConversion(JsonListConverter()).Metadata.SetValueComparer(ListComparer());
            e.Property(m => m.MissingSkills).HasConversion(JsonListConverter()).Metadata.SetValueComparer(ListComparer());
            e.Property(m => m.Suggestions).HasConversion(JsonListConverter()).Metadata.SetValueComparer(ListComparer());
        });
    }

    // SQLite has no array type, so string lists are stored as JSON text.
    private static Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<List<string>, string> JsonListConverter() =>
        new(v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>());

    private static ValueComparer<List<string>> ListComparer() =>
        new((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())), v => v.ToList());
}
