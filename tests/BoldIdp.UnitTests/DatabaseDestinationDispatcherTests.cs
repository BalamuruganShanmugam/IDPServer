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
        var write = new DatabaseWrite(new DatabaseTableWrite("T", [new ColumnMapping("a", "x]; DROP", "int", false)], [new Dictionary<string, object?>()]), []);
        var result = await sut.WriteAsync(Guid.NewGuid(), Target, write);
        Assert.False(result.Success);
        Assert.Contains("not a valid column name", result.Message);
    }

    [Theory]
    [InlineData("IdpDocumentId")]
    [InlineData("idprownumber")]
    public async Task Write_rejects_the_columns_Bold_IDP_keeps_for_itself(string column)
    {
        var write = new DatabaseWrite(new DatabaseTableWrite("T", [new ColumnMapping("a", column, "int", false)], [new Dictionary<string, object?>()]), []);
        var result = await new DatabaseDestinationDispatcher(new MissingSecret()).WriteAsync(Guid.NewGuid(), Target, write);
        Assert.False(result.Success);
        Assert.Contains("keeps for itself", result.Message);
    }

    [Fact]
    public async Task Write_rejects_two_fields_chosen_for_one_column()
    {
        var write = new DatabaseWrite(new DatabaseTableWrite("T", [new ColumnMapping("a", "X", "int", false), new ColumnMapping("b", "x", "int", false)], [new Dictionary<string, object?>()]), []);
        var result = await new DatabaseDestinationDispatcher(new MissingSecret()).WriteAsync(Guid.NewGuid(), Target, write);
        Assert.Contains("More than one field is written to column", result.Message);
    }

    [Theory]
    [InlineData("drop", "T", null, null, "Unknown change")]
    [InlineData("renameColumn", "T", "a", null, "needs valid old and new names")]
    [InlineData("renameColumn", "T", "a", "IdpDocumentId", "reserved column name")]
    [InlineData("manage", "T;--", null, null, "not a valid table name")]
    public async Task Changes_are_validated_before_connecting(string kind, string table, string? from, string? to, string message)
    {
        var result = await new DatabaseDestinationDispatcher(new MissingSecret()).ApplyChangesAsync(Guid.NewGuid(), Target, [new DatabaseSchemaChange(kind, table, from, to)]);
        Assert.False(result.Success);
        Assert.Contains(message, result.Message);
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
