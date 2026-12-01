using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>The last schema maintenance time, kept in the database so a restart or another server shows the same value.</summary>
public sealed class DatabaseSchemaAdministrationState : ISchemaAdministrationState
{
    private const string Key = "schema-admin.last-maintenance";

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseSchemaAdministrationState(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    // The interface is synchronous (a property); these calls are rare (the stats screen and the maintenance button).
    public DateTimeOffset? LastMaintenance
    {
        get
        {
            _store.EnsureDatabaseReadyAsync().GetAwaiter().GetResult();
            using var db = _contexts.CreateDbContext();
            var value = db.SystemState.AsNoTracking().Where(x => x.Key == Key).Select(x => x.Value).FirstOrDefault();
            return DateTimeOffset.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;
        }
        set
        {
            _store.EnsureDatabaseReadyAsync().GetAwaiter().GetResult();
            using var db = _contexts.CreateDbContext();
            if (value is null)
            {
                db.SystemState.Where(x => x.Key == Key).ExecuteDelete();
                return;
            }

            var text = value.Value.ToString("O");
            var now = DateTime.UtcNow;
            var updated = db.SystemState.Where(x => x.Key == Key)
                .ExecuteUpdate(set => set.SetProperty(x => x.Value, text).SetProperty(x => x.UpdatedAtUtc, now));
            if (updated == 0)
            {
                try
                {
                    db.SystemState.Add(new SystemStateRow { Key = Key, Value = text, UpdatedAtUtc = now });
                    db.SaveChanges();
                }
                catch (DbUpdateException)
                {
                    // Another server inserted it first; update that row.
                    db.ChangeTracker.Clear();
                    db.SystemState.Where(x => x.Key == Key)
                        .ExecuteUpdate(set => set.SetProperty(x => x.Value, text).SetProperty(x => x.UpdatedAtUtc, now));
                }
            }
        }
    }
}
