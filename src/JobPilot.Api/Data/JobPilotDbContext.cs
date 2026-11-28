using System.Text.Json;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace JobPilot.Api.Data;

/// <summary>
/// EF Core's view of the database. Global query filters make every query see only the signed-in user's rows,
/// so a controller can never return another person's data by forgetting a WHERE clause.
/// </summary>
public class JobPilotDbContext(DbContextOptions<JobPilotDbContext> options, ICurrentUser? currentUser = null) : DbContext(options)
{
    // EF Core reads this property every time a query runs, so each request is filtered by its own user.
    private int? CurrentUserId => currentUser?.UserId;

    public DbSet<User> Users => Set<User>();
    public DbSet<CoverLetter> CoverLetters => Set<CoverLetter>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<StageEvent> StageEvents => Set<StageEvent>();
    public DbSet<FollowUp> FollowUps => Set<FollowUp>();
    public DbSet<Resume> Resumes => Set<Resume>();
    public DbSet<MatchResult> MatchResults => Set<MatchResult>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.Property(u => u.Email).HasMaxLength(256);
            e.Property(u => u.DisplayName).HasMaxLength(100);
            e.HasIndex(u => u.Email).IsUnique();
        });

        b.Entity<JobApplication>(e =>
        {
            e.HasQueryFilter(a => a.UserId == CurrentUserId);
            e.HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => new { a.UserId, a.Status });
            e.HasMany(a => a.CoverLetters).WithOne(c => c.JobApplication).HasForeignKey(c => c.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(a => a.Company).HasMaxLength(200);
            e.Property(a => a.Position).HasMaxLength(200);
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(a => a.Status);
            e.HasMany(a => a.StageHistory).WithOne(s => s.JobApplication!).HasForeignKey(s => s.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(a => a.FollowUps).WithOne(f => f.JobApplication!).HasForeignKey(f => f.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(a => a.Matches).WithOne(m => m.JobApplication).HasForeignKey(m => m.JobApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Resume>(e =>
        {
            e.HasQueryFilter(r => r.UserId == CurrentUserId);
            e.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CoverLetter>(e =>
        {
            e.HasQueryFilter(c => c.JobApplication!.UserId == CurrentUserId);
            e.Property(c => c.Tone).HasMaxLength(20);
            e.HasOne(c => c.Resume).WithMany().HasForeignKey(c => c.ResumeId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<StageEvent>(e =>
        {
            e.HasQueryFilter(s => s.JobApplication!.UserId == CurrentUserId);
            e.Property(s => s.FromStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(s => s.ToStatus).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<FollowUp>(e =>
        {
            e.HasQueryFilter(f => f.JobApplication!.UserId == CurrentUserId);
            e.Property(f => f.Title).HasMaxLength(200);
            e.HasIndex(f => new { f.IsCompleted, f.DueAt });
        });

        b.Entity<MatchResult>(e =>
        {
            e.HasQueryFilter(m => m.JobApplication!.UserId == CurrentUserId);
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
