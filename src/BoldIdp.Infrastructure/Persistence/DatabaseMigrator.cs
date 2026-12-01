using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>A configuration or deployment problem with the database schema that retrying cannot fix.</summary>
public sealed class DatabaseSchemaException : InvalidOperationException
{
    public DatabaseSchemaException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Brings the Bold IDP database to the schema this build expects, using EF Core migrations (code first).
/// <list type="bullet">
/// <item><c>Database:ApplyMigrationsOnStartup=true</c> (default): creates the database if needed and applies every
/// migration that is not yet recorded in <c>__EFMigrationsHistory</c>.</item>
/// <item><c>false</c>: changes nothing; the DBA applies the release SQL script. Start-up stops if migrations are missing.</item>
/// </list>
/// Customers never run <c>dotnet ef</c>; migrations are compiled into the application.
/// </summary>
internal static class DatabaseMigrator
{
    public static async Task<IReadOnlyList<string>> MigrateAsync(
        BoldIdpDbContext db,
        DatabaseProvider provider,
        bool applyMigrations,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var known = db.Database.GetMigrations().ToList();
        if (known.Count == 0)
        {
            throw new DatabaseSchemaException(
                $"This build contains no EF Core migrations for {provider}. Generate them before running with a database " +
                "(see scripts/db/ef-migrations.ps1 or scripts/db/ef-migrations.sh), then rebuild.");
        }

        if (applyMigrations)
        {
            await BaselineScriptCreatedDatabaseAsync(db, provider, known[0], logger, cancellationToken);
            await db.Database.MigrateAsync(cancellationToken);
        }
        else
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count > 0)
            {
                throw new DatabaseSchemaException(
                    $"The database is missing {pending.Count} migration(s): {string.Join(", ", pending)}. " +
                    "Ask your DBA to run the SQL script shipped with this release, or set Database:ApplyMigrationsOnStartup=true.");
            }
        }

        return (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
    }

    /// <summary>
    /// Databases created by earlier builds (start-up SQL scripts, before migrations) already have the
    /// <c>bold_entities</c> table but no migration history. Record the initial migration as applied so EF Core does not try
    /// to create the table again. Runs only in that exact situation.
    /// </summary>
    private static async Task BaselineScriptCreatedDatabaseAsync(
        BoldIdpDbContext db,
        DatabaseProvider provider,
        string initialMigrationId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!await db.Database.CanConnectAsync(cancellationToken))
        {
            return; // The database does not exist yet; MigrateAsync creates it.
        }

        var history = db.GetService<IHistoryRepository>();
        if (await history.ExistsAsync(cancellationToken))
        {
            return; // Already managed by migrations.
        }

        if (!await TableExistsAsync(db, provider, BoldIdpDbContext.EntitiesTable, cancellationToken))
        {
            return; // Empty database: the initial migration creates everything.
        }

        await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            history.GetInsertScript(new HistoryRow(initialMigrationId, ProductInfo.GetVersion())),
            cancellationToken);

        logger.LogWarning(
            "Existing Bold IDP tables found without migration history; recorded {Migration} as applied. Later migrations are applied normally.",
            initialMigrationId);
    }

    private static async Task<bool> TableExistsAsync(BoldIdpDbContext db, DatabaseProvider provider, string table, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = provider == DatabaseProvider.PostgreSql
                ? $"SELECT CASE WHEN to_regclass('{table}') IS NULL THEN 0 ELSE 1 END"
                : $"SELECT CASE WHEN OBJECT_ID(N'{table}', N'U') IS NULL THEN 0 ELSE 1 END";
            var result = await command.ExecuteScalarAsync(cancellationToken);
            return Convert.ToInt32(result) == 1;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
