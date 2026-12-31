using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>Passwords, keys and tokens of sources created through /integrations/sources are encrypted in the database, also those an earlier version saved.</summary>
public sealed class SourceSecretEncryptionTests
{
    private const string Configuration = """{"host":"files.company.com","username":"idp","password":"Pa55-word"}""";
    private readonly string _connection = TestPostgres.Server + ";Database=boldidp_test_" + Guid.NewGuid().ToString("N");

    [PostgresFact]
    public async Task Source_secrets_are_encrypted_when_saved_and_old_ones_once_at_start()
    {
        var contexts = new Contexts(_connection);
        await using var db = contexts.CreateDbContext();
        try
        {
            var options = Options.Create(new DatabaseOptions { Provider = "PostgreSql", ConnectionString = _connection, ApplyMigrationsOnStartup = true });
            var store = new PersistentStateStore(contexts, new PersistenceSerializer(), options, NullLogger<PersistentStateStore>.Instance);
            var sources = new DatabaseIntegrationSourceRepository(contexts, store, new AesGcmSecretProtector(new byte[32]));
            var tenant = Guid.NewGuid();

            // New source: the caller sees its password, the database does not.
            var created = await sources.CreateAsync(New(tenant, "New"));
            Assert.Equal(Configuration, created.ConfigurationJson);
            Assert.DoesNotContain("Pa55-word", await StoredAsync(created.Id));
            Assert.Contains("files.company.com", await StoredAsync(created.Id));

            // Every way to read it returns the password, and a changed password is encrypted too.
            var loaded = (await sources.GetByIdAsync(created.Id, tenant))!;
            Assert.Equal(Configuration, loaded.ConfigurationJson);
            Assert.Equal(Configuration, (await sources.GetAllByTenantAsync(tenant)).Single().ConfigurationJson);
            Assert.Equal(Configuration, (await sources.GetByTypeAsync(tenant, created.SourceType)).Single().ConfigurationJson);
            loaded.ConfigurationJson = Configuration.Replace("Pa55-word", "Changed-1");
            loaded.IsEnabled = true;
            loaded.Status = IntegrationConfigStatus.Active;
            Assert.Contains("Changed-1", (await sources.UpdateAsync(loaded)).ConfigurationJson);
            Assert.DoesNotContain("Changed-1", await StoredAsync(created.Id));
            Assert.Contains("Changed-1", (await sources.GetActiveAsync(tenant)).Single().ConfigurationJson);

            // Saved in plain text by an earlier version: readable at once, encrypted exactly once, otherwise unchanged.
            var old = New(tenant, "Old");
            old.Version = 4;
            db.IntegrationSources.Add(old);
            await db.SaveChangesAsync();
            Assert.Equal(Configuration, (await sources.GetByIdAsync(old.Id, tenant))!.ConfigurationJson);
            Assert.Equal(1, await sources.EncryptSavedSecretsAsync());
            var stored = await StoredAsync(old.Id);
            Assert.DoesNotContain("Pa55-word", stored);
            Assert.Equal(0, await sources.EncryptSavedSecretsAsync());
            Assert.Equal(stored, await StoredAsync(old.Id));
            var read = (await sources.GetByIdAsync(old.Id, tenant))!;
            Assert.Equal(Configuration, read.ConfigurationJson);
            Assert.Equal(4, read.Version);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }

        async Task<string> StoredAsync(Guid id)
        {
            await using var check = contexts.CreateDbContext();
            return await check.IntegrationSources.AsNoTracking().Where(x => x.Id == id).Select(x => x.ConfigurationJson).SingleAsync();
        }
    }

    private static IntegrationSource New(Guid tenant, string name) =>
        new() { TenantId = tenant, Name = name, SourceType = IntegrationSourceType.SFTP, ConfigurationJson = Configuration };

    private sealed class Contexts(string connection) : IDbContextFactory<BoldIdpDbContext>
    {
        public BoldIdpDbContext CreateDbContext() =>
            new PostgreSqlBoldIdpDbContext(new DbContextOptionsBuilder<PostgreSqlBoldIdpDbContext>().UseNpgsql(connection).Options);
    }
}
