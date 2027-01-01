using JobPilot.Api.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace JobPilot.Tests;

public class DatabaseSetupTests
{
    private static IConfiguration Config(string? provider) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = provider }).Build();

    [Theory]
    [InlineData(null, "Sqlite")]
    [InlineData("sqlite", "Sqlite")]
    [InlineData("Postgres", "Postgres")]
    [InlineData("postgresql", "Postgres")]
    public void Provider_names_are_forgiving(string? value, string expected) => Assert.Equal(expected, DatabaseSetup.ProviderName(Config(value)));

    [Fact]
    public void Unknown_provider_is_a_clear_error()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DatabaseSetup.ProviderName(Config("MySql")));
        Assert.Contains("Postgres", ex.Message);
    }

    [Fact]
    public void Database_urls_from_hosting_providers_are_converted()
    {
        var cs = new NpgsqlConnectionStringBuilder(DatabaseSetup.ToNpgsqlConnectionString(
            "postgresql://job%40pilot:p%3Ass@db.example.com:6543/jobpilot?sslmode=require"));
        Assert.Equal("db.example.com", cs.Host);
        Assert.Equal(6543, cs.Port);
        Assert.Equal("jobpilot", cs.Database);
        Assert.Equal("job@pilot", cs.Username);
        Assert.Equal("p:ss", cs.Password);
        Assert.Equal(SslMode.Require, cs.SslMode);

        Assert.Equal(5432, new NpgsqlConnectionStringBuilder(DatabaseSetup.ToNpgsqlConnectionString("postgres://u:p@host/db")).Port);
    }

    [Fact]
    public void Neon_urls_with_channel_binding_work()
    {
        var cs = new NpgsqlConnectionStringBuilder(DatabaseSetup.ToNpgsqlConnectionString(
            "postgresql://neondb_owner:pw@ep-cool-1.us-east-2.aws.neon.tech/jobpilot?sslmode=require&channel_binding=require"));
        Assert.Equal("ep-cool-1.us-east-2.aws.neon.tech", cs.Host);
        Assert.Equal(SslMode.Require, cs.SslMode);
        Assert.Equal(ChannelBinding.Require, cs.ChannelBinding);
    }

    [Fact]
    public void Normal_connection_strings_are_left_alone() =>
        Assert.Equal("Host=localhost;Database=jobpilot", DatabaseSetup.ToNpgsqlConnectionString("Host=localhost;Database=jobpilot"));
}
