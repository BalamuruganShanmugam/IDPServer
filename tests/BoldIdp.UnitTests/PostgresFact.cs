using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// A test that needs a real PostgreSQL server. Set BOLDIDP_TEST_POSTGRES to a connection string without a database name to run it; every test
/// class creates and deletes its own database. Without the variable the test is reported as skipped, never as passed (work item 0001).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute() => Skip = TestPostgres.SkipReason;
}

/// <inheritdoc cref="PostgresFactAttribute"/>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute() => Skip = TestPostgres.SkipReason;
}

public static class TestPostgres
{
    private static readonly string? Configured = Environment.GetEnvironmentVariable("BOLDIDP_TEST_POSTGRES");

    public static string? SkipReason => string.IsNullOrWhiteSpace(Configured) ? "Needs PostgreSQL: BOLDIDP_TEST_POSTGRES is not set." : null;

    // Many tests create and delete databases at the same time, so a busy server can need longer than the default 15 seconds to accept a connection.
    public static string Server => (Configured ?? throw new InvalidOperationException(SkipReason)) + ";Timeout=60";
}
