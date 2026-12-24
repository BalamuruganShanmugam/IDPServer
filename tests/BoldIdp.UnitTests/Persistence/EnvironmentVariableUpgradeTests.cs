using BoldIdp.Application;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>Work item 0001: an upgrade moves saved environment variables to the organisation, so destinations and the AI key find them. None is lost.</summary>
public sealed class EnvironmentVariableUpgradeTests
{
    private static readonly Guid Integrations = new("00000000-0000-0000-0000-000000000001");
    private readonly string _database = "boldidp_test_" + Guid.NewGuid().ToString("N");

    [PostgresFact]
    public Task PostgreSql_keeps_every_variable() => RunAsync(new PostgreSqlBoldIdpDbContext(
        new DbContextOptionsBuilder<PostgreSqlBoldIdpDbContext>().UseNpgsql(TestPostgres.Server + ";Database=" + _database).Options));

    [SqlServerFact]
    public Task SqlServer_keeps_every_variable() => RunAsync(new SqlServerBoldIdpDbContext(
        new DbContextOptionsBuilder<SqlServerBoldIdpDbContext>().UseSqlServer(
            $"Server={SqlServerFactAttribute.Server};Database={_database};Integrated Security=true;TrustServerCertificate=true").Options));

    private static async Task RunAsync(BoldIdpDbContext db)
    {
        await using var _ = db;
        try
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(m => m.EndsWith("_ExtractionFieldOrder", StringComparison.Ordinal)));
            var other = Guid.NewGuid();
            db.EnvironmentVariables.AddRange(New(Integrations, "ERP_TOKEN", "erp"), New(Integrations, "BOTH", "used"), New(DefaultTenant.Id, "BOTH", "own"), New(other, "OTHER", "x"));
            await db.SaveChangesAsync();

            await db.Database.MigrateAsync();

            var rows = await db.EnvironmentVariables.AsNoTracking().ToListAsync();
            Assert.Equal(4, rows.Count);
            Assert.Equal("erp", rows.Single(r => r.Name == "ERP_TOKEN" && r.TenantId == DefaultTenant.Id).EncryptedValue);
            Assert.Equal("own", rows.Single(r => r.Name == "BOTH" && r.TenantId == DefaultTenant.Id).EncryptedValue);
            Assert.Equal("used", rows.Single(r => r.Name == "BOTH" && r.TenantId == Integrations).EncryptedValue);
            Assert.Equal(other, rows.Single(r => r.Name == "OTHER").TenantId);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static EnvironmentVariable New(Guid tenant, string name, string value) =>
        new() { TenantId = tenant, Name = name, EncryptedValue = value, CreatedBy = "t", UpdatedBy = "t" };
}
