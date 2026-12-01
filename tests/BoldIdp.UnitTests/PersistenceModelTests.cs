using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Guards the code-first database model. None of these tests needs a running database.
/// </summary>
public sealed class PersistenceModelTests
{
    public static TheoryData<string> Providers => new() { "PostgreSql", "SqlServer" };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Model_Maps_The_Entities_Table_With_The_Expected_Columns(string provider)
    {
        using var context = CreateContext(provider);
        var entity = context.Model.FindEntityType(typeof(PersistedEntity));

        Assert.NotNull(entity);
        Assert.Equal("bold_entities", entity!.GetTableName());
        Assert.Equal(new[] { "Kind", "Id" }, entity.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Equal("payload", entity.FindProperty(nameof(PersistedEntity.Payload))!.GetColumnName());
        Assert.Equal(64, entity.FindProperty(nameof(PersistedEntity.Kind))!.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), index => index.GetDatabaseName() == "ix_bold_entities_kind_tenant");
    }

    /// <summary>
    /// Fails until migrations are generated, and whenever the model changes without a new migration.
    /// Fix: run scripts/db/ef-migrations (add) for both providers, then rebuild.
    /// </summary>
    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_Exist_And_Match_The_Current_Model(string provider)
    {
        using var context = CreateContext(provider);

        Assert.True(
            context.Database.GetMigrations().Any(),
            $"No EF Core migrations found for {provider}. Run: scripts/db/ef-migrations add InitialCreate");
        Assert.False(
            context.Database.HasPendingModelChanges(),
            $"The {provider} model has changes without a migration. Run: scripts/db/ef-migrations add <Name>");
    }

    [Theory]
    [InlineData("PostgreSql", DatabaseProvider.PostgreSql)]
    [InlineData("postgres", DatabaseProvider.PostgreSql)]
    [InlineData("SqlServer", DatabaseProvider.SqlServer)]
    [InlineData("mssql", DatabaseProvider.SqlServer)]
    [InlineData("InMemory", DatabaseProvider.InMemory)]
    [InlineData("", DatabaseProvider.InMemory)]
    public void Provider_Names_Are_Resolved(string configured, DatabaseProvider expected)
    {
        Assert.Equal(expected, DatabaseProviderResolver.Resolve(new DatabaseOptions { Provider = configured }));
    }

    [Fact]
    public void Unknown_Provider_Is_Rejected_With_A_Clear_Message()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => DatabaseProviderResolver.Resolve(new DatabaseOptions { Provider = "Oracle" }));
        Assert.Contains("PostgreSql", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrations_Are_Applied_On_Startup_By_Default()
    {
        Assert.True(new DatabaseOptions().ApplyMigrationsOnStartup);
    }

    private static BoldIdpDbContext CreateContext(string provider) => provider switch
    {
        "PostgreSql" => new PostgreSqlBoldIdpDbContextDesignTimeFactory().CreateDbContext([]),
        "SqlServer" => new SqlServerBoldIdpDbContextDesignTimeFactory().CreateDbContext([]),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };
}
