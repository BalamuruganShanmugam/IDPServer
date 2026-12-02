using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// <see cref="IPackageVersionStore"/> (REQ-2) on the generic entity table (<c>bold_entities</c>), so no migration is needed:
/// version snapshots are kind <c>schema-package-version</c> with id <c>{packageId}@{version}</c>; review pins are kind
/// <c>review-package-pin</c> with the review id. Saving a version removes older versions of that package that are neither among
/// the latest three nor pinned by any review.
/// </summary>
public sealed class DatabasePackageVersionStore : IPackageVersionStore
{
    public const string VersionKind = "schema-package-version";
    public const string PinKind = "review-package-pin";
    private const int KeepLatest = 3;

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistenceSerializer _serializer;
    private readonly PersistentStateStore _store;

    public DatabasePackageVersionStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistenceSerializer serializer, PersistentStateStore store)
    {
        _contexts = contexts;
        _serializer = serializer;
        _store = store;
    }

    private static string VersionId(string packageId, string version) => $"{packageId}@{version}";

    public async Task SaveAsync(SchemaPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        await using var db = await OpenAsync(cancellationToken);
        var packageId = package.PackageId.Value;
        var id = VersionId(packageId, package.PackageVersion.Value);
        if (await db.Entities.AnyAsync(x => x.Kind == VersionKind && x.Id == id, cancellationToken)) return;

        var payload = _serializer.Serialize(package);
        db.Entities.Add(new PersistedEntity { Kind = VersionKind, Id = id, UpdatedAtUtc = DateTimeOffset.UtcNow, Payload = payload, PayloadHash = PersistenceSerializer.Hash(payload) });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another instance stored the same version first; versions are immutable, so either copy is right.
            return;
        }

        await PruneAsync(db, packageId, cancellationToken);
    }

    private async Task PruneAsync(BoldIdpDbContext db, string packageId, CancellationToken cancellationToken)
    {
        var prefix = packageId + "@";
        var versions = await db.Entities.Where(x => x.Kind == VersionKind && x.Id.StartsWith(prefix))
            .OrderByDescending(x => x.UpdatedAtUtc).Select(x => x.Id).ToListAsync(cancellationToken);
        if (versions.Count <= KeepLatest) return;
        var pinned = (await db.Entities.Where(x => x.Kind == PinKind).Select(x => x.Payload).ToListAsync(cancellationToken))
            .Select(ReadPin).Where(p => p is not null && string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
            .Select(p => VersionId(p!.PackageId, p.Version)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remove = versions.Skip(KeepLatest).Where(v => !pinned.Contains(v)).ToList();
        if (remove.Count > 0) await db.Entities.Where(x => x.Kind == VersionKind && remove.Contains(x.Id)).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<SchemaPackage?> GetAsync(string packageId, string version, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var id = VersionId(packageId, version);
        var row = await db.Entities.AsNoTracking().FirstOrDefaultAsync(x => x.Kind == VersionKind && x.Id == id, cancellationToken);
        return row is null ? null : (SchemaPackage)_serializer.Deserialize(row.Payload, typeof(SchemaPackage));
    }

    public async Task PinAsync(Guid reviewId, Guid tenantId, PackagePin pin, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var id = reviewId.ToString("D");
        if (await db.Entities.AnyAsync(x => x.Kind == PinKind && x.Id == id, cancellationToken)) return;
        var payload = JsonSerializer.Serialize(pin);
        db.Entities.Add(new PersistedEntity { Kind = PinKind, Id = id, TenantId = tenantId, UpdatedAtUtc = DateTimeOffset.UtcNow, Payload = payload, PayloadHash = PersistenceSerializer.Hash(payload) });
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { /* already pinned by another instance: the first pin wins */ }
    }

    public async Task<PackagePin?> GetPinAsync(Guid reviewId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var id = reviewId.ToString("D");
        var payload = await db.Entities.AsNoTracking().Where(x => x.Kind == PinKind && x.Id == id).Select(x => x.Payload).FirstOrDefaultAsync(cancellationToken);
        return payload is null ? null : ReadPin(payload);
    }

    public async Task<int> CountPinsAsync(string packageId, string version, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var payloads = await db.Entities.AsNoTracking().Where(x => x.Kind == PinKind).Select(x => x.Payload).ToListAsync(cancellationToken);
        return payloads.Select(ReadPin).Count(p => p is not null && string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase) && p.Version == version);
    }

    private static PackagePin? ReadPin(string payload)
    {
        try { return JsonSerializer.Deserialize<PackagePin>(payload); }
        catch (JsonException) { return null; }
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }
}
