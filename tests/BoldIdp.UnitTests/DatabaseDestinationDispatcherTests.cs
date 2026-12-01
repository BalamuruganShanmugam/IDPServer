using BoldIdp.Application.Abstractions;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public class DatabaseDestinationDispatcherTests
{
    private sealed class MissingSecret : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken ct = default) =>
            throw new InvalidOperationException("Referenced environment variable 'X' was not found.");
    }

    private static readonly DatabaseTarget Target = new("SQL Server", "tcp:localhost,1", "Db", "u", "env:X", "dbo", "T");

    [Theory]
    [InlineData("Invoices", true)]
    [InlineData("a1_b", true)]
    [InlineData("1abc", false)]
    [InlineData("a; DROP TABLE x", false)]
    [InlineData("a-b", false)]
    public void Validates_identifiers(string name, bool ok) => Assert.Equal(ok, DatabaseDestinationDispatcher.IsValidIdentifier(name));

    [Theory]
    [InlineData("nvarchar(100)", true)]
    [InlineData("decimal(18,2)", true)]
    [InlineData("int", true)]
    [InlineData("int); DROP TABLE x;--", false)]
    public void Validates_types(string type, bool ok) => Assert.Equal(ok, DatabaseDestinationDispatcher.IsValidSqlType(type));

    [Fact]
    public async Task Insert_rejects_unsafe_column_name()
    {
        var sut = new DatabaseDestinationDispatcher(new MissingSecret());
        var result = await sut.InsertAsync(Guid.NewGuid(), Target, new[] { new ColumnMapping("a", "x]; DROP", "int", false) }, new Dictionary<string, object?>());
        Assert.False(result.Success);
        Assert.Contains("not a valid column name", result.Message);
    }

    [Fact]
    public async Task Test_reports_missing_secret()
    {
        var sut = new DatabaseDestinationDispatcher(new MissingSecret());
        var result = await sut.TestAsync(Guid.NewGuid(), Target);
        Assert.False(result.Success);
        Assert.Contains("environment variable", result.Message);
    }
}
