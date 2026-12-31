using BoldIdp.Hosting;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>
/// Runs the library tests on a real database. Set BOLDIDP_TEST_HOSTING_DATABASE to PostgreSql or SqlServer, and the server in
/// BOLDIDP_TEST_POSTGRES or BOLDIDP_TEST_SQLSERVER, as for the unit tests. Every app gets its own database, deleted afterwards.
/// Without the variable the tests keep everything in memory.
/// </summary>
internal static class TestDatabase
{
    public static readonly string? Provider = Environment.GetEnvironmentVariable("BOLDIDP_TEST_HOSTING_DATABASE") is { Length: > 0 } value ? value : null;

    /// <summary>Gives the app a new database and returns its connection string; null when the tests keep everything in memory.</summary>
    public static string? Use(BoldIdpOptions options)
    {
        if (Provider is null) return null;

        var name = $"boldidp_hosting_{Guid.NewGuid():N}";
        options.DatabaseProvider = Provider;
        options.ConnectionString = Provider == "PostgreSql"
            ? $"{Server("BOLDIDP_TEST_POSTGRES")};Database={name}"
            : $"Server={Server("BOLDIDP_TEST_SQLSERVER")};Database={name};Integrated Security=true;TrustServerCertificate=true";
        return options.ConnectionString;
    }

    public static async Task DropAsync(string connectionString)
    {
        await using BoldIdpDbContext db = Provider == "PostgreSql"
            ? new PostgreSqlBoldIdpDbContext(new DbContextOptionsBuilder<PostgreSqlBoldIdpDbContext>().UseNpgsql(connectionString).Options)
            : new SqlServerBoldIdpDbContext(new DbContextOptionsBuilder<SqlServerBoldIdpDbContext>().UseSqlServer(connectionString).Options);
        await db.Database.EnsureDeletedAsync();
    }

    private static string Server(string variable) =>
        Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException($"{variable} is not set.");
}

/// <summary>A test of something the in-memory store does not check. Without a real database it is skipped, never passed.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute() => Skip = TestDatabase.Provider is null ? "Needs a database: BOLDIDP_TEST_HOSTING_DATABASE is not set." : null;
}
