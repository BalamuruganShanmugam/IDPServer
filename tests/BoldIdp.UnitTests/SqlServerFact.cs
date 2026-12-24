using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// A test that needs a real SQL Server. Set BOLDIDP_TEST_SQLSERVER to a server name that accepts Windows sign-in, for example
/// "(localdb)\MSSQLLocalDB", to run it; the test creates and deletes its own database. Without it the test is skipped, never passed.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute() => Skip = string.IsNullOrWhiteSpace(Server) ? "Needs SQL Server: BOLDIDP_TEST_SQLSERVER is not set." : null;

    public static string? Server => Environment.GetEnvironmentVariable("BOLDIDP_TEST_SQLSERVER");
}
