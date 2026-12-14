using System.Text.Json;
using JobPilot.Api.Models;
using JobPilot.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace JobPilot.Api.Data;

/// <summary>
/// EF Core's view of the database. Global query filters make every query see only the signed-in user's rows,
/// so a controller can never return another person's data by forgetting a WHERE clause.
/// The same model works on SQLite and PostgreSQL; see <see cref="DatabaseSetup"/> for how one is picked.
/// </summary>
public class JobPilotDbContext : DbContext
{
    private readonly ICurrentUser? _currentUser;

    public JobPilotDbContext(DbContextOptions<JobPilotDbContext> options, ICurrentUser? currentUser = null) : base(options) =>
        _currentUser = currentUser;

    /// <summary>For <see cref="PostgresJobPilotDbContext"/>, which only exists to keep its own set of migrations.</summary>
    protected JobPilotDbContext(DbContextOptions options, ICurrentUser? currentUser) : base(options) =>
        _currentUser = currentUser;

    // EF Core reads this property every time a query runs, so each request is filtered by its own user.
    private int? CurrentUserId => _currentUser?.UserId;

    public DbSet<User> Users => Set<User>();
    public DbSet<CoverLetter> CoverLetters => Set<CoverLetter>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<StageEvent> StageEvents => Set<StageEvent>();
    public DbSet<FollowUp> FollowUps => Set<FollowUp>();
    public DbSet<Resume> Resumes => Set<Resume>();
    public DbSet<MatchResult> MatchResults => Set<MatchResult>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<AiCacheEntry> AiCache => Set<AiCacheEntry>();
    public DbSet<AiUsage> AiUsage => Set<AiUsage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // Every date in JobPilot is UTC. Saying so explicitly keeps PostgreSQL ("timestamp with time zone")
        // happy, and makes dates read back from SQLite come out as UTC too.
        c.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        c.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.Property(u => u.Email).HasMaxLength(256);
            e.Property(u => u.DisplayName).HasMaxLength(100);
            e.HasIndex(u => u.Email).IsUnique();
        });

        b.Entity<RefreshToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PasswordResetToken>(e =>
        {
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AiCacheEntry>(e =>
        {
            e.Property(c => c.Key).HasMaxLength(64);
            e.Property(c => c.Kind).HasMaxLength(40);
            e.HasIndex(c => c.Key).IsUnique();
        });

        b.Entity<AiUsage>(e =>
        {
            e.HasIndex(u => new { u.UserId, u.Day }).IsUnique();
            e.HasOne(u => u.User).WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Cascade);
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

    private class UtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private static ValueComparer<List<string>> ListComparer() =>
        new((a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())), v => v.ToList());
}
