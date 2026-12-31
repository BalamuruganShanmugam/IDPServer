using System.Data.Common;
using BoldIdp.Application;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>Release audit H6: a SQL Server backup of a Bold IDP database can be restored, is complete, and is ready for this version of the server.</summary>
public sealed class SqlServerRestoreTests
{
    private readonly string _original = "boldidp_test_" + Guid.NewGuid().ToString("N");

    private static SqlServerBoldIdpDbContext Open(string database) => new(
        new DbContextOptionsBuilder<SqlServerBoldIdpDbContext>().UseSqlServer(
            $"Server={SqlServerFactAttribute.Server};Database={database};Integrated Security=true;TrustServerCertificate=true",
            o => o.CommandTimeout(120)).Options);

    [SqlServerFact]
    public async Task A_backup_can_be_restored_without_losing_anything()
    {
        var restoredName = _original + "_restored";
        string? file = null;
        await using var original = Open(_original);
        await using var restored = Open(restoredName);
        try
        {
            await original.Database.MigrateAsync();
            for (var i = 0; i < 50; i++)
            {
                original.EnvironmentVariables.Add(new EnvironmentVariable
                {
                    TenantId = DefaultTenant.Id, Name = $"VALUE_{i}", EncryptedValue = $"Müller & Söhne ₹ {i}", CreatedBy = "t", UpdatedBy = "t"
                });
            }

            await original.SaveChangesAsync();
            var before = await RowsPerTableAsync(original);

            // The backup goes to the server's own backup folder; LocalDB has none and uses the temporary folder of the person who runs the test.
            var folder = (await RowsAsync(original, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(260))"))[0][0];
            file = Path.Combine(string.IsNullOrWhiteSpace(folder) ? Path.GetTempPath() : folder, _original + ".bak");
            await RunAsync(original, $"BACKUP DATABASE [{_original}] TO DISK = N'{Quote(file)}' WITH INIT, CHECKSUM");

            var moves = (await RowsAsync(original, "SELECT name, physical_name FROM sys.database_files"))
                .Select((f, i) => $"MOVE N'{Quote(f[0])}' TO N'{Quote(Path.Combine(Path.GetDirectoryName(f[1])!, $"{restoredName}_{i}{Path.GetExtension(f[1])}"))}'");
            await RunAsync(original, $"RESTORE DATABASE [{restoredName}] FROM DISK = N'{Quote(file)}' WITH CHECKSUM, {string.Join(", ", moves)}");

            Assert.Equal(before, await RowsPerTableAsync(restored));
            var values = await restored.EnvironmentVariables.AsNoTracking().ToDictionaryAsync(v => v.Name, v => v.EncryptedValue);
            Assert.Equal(50, values.Count);
            Assert.All(Enumerable.Range(0, 50), i => Assert.Equal($"Müller & Söhne ₹ {i}", values[$"VALUE_{i}"]));
            Assert.Empty(await restored.Database.GetPendingMigrationsAsync());
            await RunAsync(restored, $"DBCC CHECKDB ([{restoredName}]) WITH NO_INFOMSGS");
        }
        finally
        {
            await restored.Database.EnsureDeletedAsync();
            await original.Database.EnsureDeletedAsync();
            if (file is not null && File.Exists(file))
            {
                try { File.Delete(file); }
                catch (UnauthorizedAccessException) { /* the backup folder belongs to the SQL Server service */ }
            }
        }
    }

    private static string Quote(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    private static async Task<SortedDictionary<string, string>> RowsPerTableAsync(DbContext db) => new((await RowsAsync(db,
        "SELECT t.name, CAST(SUM(p.rows) AS nvarchar(20)) FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1) GROUP BY t.name"))
        .ToDictionary(r => r[0], r => r[1]), StringComparer.Ordinal);

    private static async Task RunAsync(DbContext db, string sql)
    {
        await using var command = await CommandAsync(db, sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string[]>> RowsAsync(DbContext db, string sql)
    {
        await using var command = await CommandAsync(db, sql);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync())
        {
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? string.Empty : reader.GetString(i)).ToArray());
        }

        return rows;
    }

    private static async Task<DbCommand> CommandAsync(DbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync();
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        return command;
    }
}
