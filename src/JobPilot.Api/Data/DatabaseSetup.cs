using JobPilot.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace JobPilot.Api.Data;

/// <summary>
/// Picks the database from configuration:
/// <c>Database:Provider</c> = <c>Sqlite</c> (default, a single file, zero setup) or <c>Postgres</c> (a real database server,
/// for running several copies of the app or a bigger data set). The code above this layer doesn't know which one it's using.
/// </summary>
public static class DatabaseSetup
{
    public const string Sqlite = "Sqlite";
    public const string Postgres = "Postgres";

    public static string ProviderName(IConfiguration config)
    {
        var value = config["Database:Provider"];
        if (string.IsNullOrWhiteSpace(value) || value.Equals(Sqlite, StringComparison.OrdinalIgnoreCase)) return Sqlite;
        if (value.Equals(Postgres, StringComparison.OrdinalIgnoreCase) || value.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)) return Postgres;
        throw new InvalidOperationException($"Database:Provider must be \"{Sqlite}\" or \"{Postgres}\", not \"{value}\".");
    }

    public static IServiceCollection AddJobPilotDatabase(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("JobPilot");
        if (ProviderName(config) == Postgres)
        {
            var cs = ToNpgsqlConnectionString(connectionString ?? config["DATABASE_URL"]
                ?? throw new InvalidOperationException("Set ConnectionStrings__JobPilot to your PostgreSQL connection string."));
            // Registered as JobPilotDbContext, so controllers ask for JobPilotDbContext and get the PostgreSQL one.
            services.AddDbContext<JobPilotDbContext, PostgresJobPilotDbContext>(o =>
                o.UseNpgsql(cs, pg => pg.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery).EnableRetryOnFailure()));
        }
        else
        {
            services.AddDbContext<JobPilotDbContext>(o =>
                o.UseSqlite(connectionString ?? "Data Source=jobpilot.db",
                    sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
        }
        return services;
    }

    /// <summary>
    /// Hosts like Render and Heroku give the database as a URL (postgres://user:pass@host:5432/db),
    /// but Npgsql wants "Host=...;Username=...". This accepts either.
    /// </summary>
    public static string ToNpgsqlConnectionString(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return value;

        var uri = new Uri(value);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        };
        // Keep settings like ?sslmode=require from the URL. libpq names such as channel_binding (in Neon's URLs)
        // are "Channel Binding" to Npgsql; settings Npgsql doesn't know are skipped.
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]);
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
            if (builder.ContainsKey(key)) builder[key] = val;
            else if (builder.ContainsKey(key.Replace('_', ' '))) builder[key.Replace('_', ' ')] = val;
        }
        return builder.ConnectionString;
    }
}

/// <summary>
/// The same model as <see cref="JobPilotDbContext"/>. It's a separate class only because EF Core keeps one set of
/// migrations per context class, and SQLite and PostgreSQL need different SQL (Migrations/ vs Migrations/Postgres/).
/// </summary>
public class PostgresJobPilotDbContext(DbContextOptions<PostgresJobPilotDbContext> options, ICurrentUser? currentUser = null)
    : JobPilotDbContext(options, currentUser);

/// <summary>Lets <c>dotnet ef migrations add X --context JobPilotDbContext</c> build the SQLite model without starting the app.</summary>
public class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<JobPilotDbContext>
{
    public JobPilotDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<JobPilotDbContext>().UseSqlite("Data Source=jobpilot.db").Options);
}

/// <summary>
/// Lets <c>dotnet ef migrations add X --context PostgresJobPilotDbContext --output-dir Migrations/Postgres</c> run
/// without a database server: generating a migration only needs the model, not a connection.
/// </summary>
public class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresJobPilotDbContext>
{
    public PostgresJobPilotDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresJobPilotDbContext>().UseNpgsql("Host=localhost;Database=jobpilot").Options);
}
