using BoldIdp.Application.Identity;

namespace BoldIdp.Application.Monitoring;

/// <summary>
/// FR-011.4: Home, Monitor and Analytics count only documents whose schema the caller covers. A caller with Analytics.Read uses
/// that permission's scope; a caller without it (Home summary and pipeline need only sign-in) uses the union of all their scopes.
/// Documents not yet classified have no schema and are always counted. Outside a request nothing is filtered.
/// </summary>
public sealed class ScopedMonitoringReadStore : IMonitoringReadStore
{
    private readonly IMonitoringReadStore _inner;
    private readonly ICallerPrincipalAccessor _caller;
    private readonly ICallerSchemaScope _scope;

    public ScopedMonitoringReadStore(IMonitoringReadStore inner, ICallerPrincipalAccessor caller, ICallerSchemaScope scope)
    {
        _inner = inner;
        _caller = caller;
        _scope = scope;
    }

    private async Task<IReadOnlyCollection<string>?> NamesAsync(IReadOnlyCollection<string>? requested, CancellationToken ct)
    {
        var permission = _caller.Principal?.HasClaim(AnalyticsPermissions.ClaimType, AnalyticsPermissions.Read) == true
            ? AnalyticsPermissions.Read
            : PermissionScopes.Any;
        var names = (await _scope.ForAsync(permission, ct)).Names;
        (_names, _resolved) = (names, true);
        if (names is null)
        {
            return requested;
        }

        return requested is null ? names : requested.Intersect(names, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private IReadOnlyCollection<string>? _names;
    private bool _resolved;

    /// <summary>True when the caller's scope covers the schema (the Monitor overview shows one row per covered schema).</summary>
    public bool Covers(string schemaName) => !_resolved || _names is null || _names.Contains(schemaName, StringComparer.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<T>> FilterAsync<T>(IReadOnlyList<T> rows, Func<T, string?> schema, CancellationToken ct)
    {
        var names = await NamesAsync(null, ct);
        return names is null ? rows : rows.Where(r => MonitoringFacts.InSchemas(schema(r), names)).ToArray();
    }

    public async Task<IReadOnlyList<LiveDocumentCount>> CountLiveDocumentsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await FilterAsync(await _inner.CountLiveDocumentsAsync(tenantId, cancellationToken), r => r.SchemaName, cancellationToken);

    public async Task<IReadOnlyDictionary<DateTimeOffset, int>> CountReceivedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, TimeInterval interval, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
        await _inner.CountReceivedAsync(tenantId, from, to, interval, await NamesAsync(schemaNames, cancellationToken), cancellationToken);

    public async Task<IReadOnlyDictionary<string, int>> CountSourcesAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
        await _inner.CountSourcesAsync(tenantId, from, to, await NamesAsync(schemaNames, cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<FinishedDocumentRow>> GetFinishedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        await FilterAsync(await _inner.GetFinishedAsync(tenantId, from, to, cancellationToken), r => r.SchemaName, cancellationToken);

    public async Task<IReadOnlyList<DecidedReviewRow>> GetDecidedReviewsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        await FilterAsync(await _inner.GetDecidedReviewsAsync(tenantId, from, to, cancellationToken), r => r.SchemaName, cancellationToken);

    public async Task<IReadOnlyList<ProcessingRunRow>> GetProcessingRunsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        await FilterAsync(await _inner.GetProcessingRunsAsync(tenantId, from, to, cancellationToken), r => r.SchemaName, cancellationToken);

    public async Task<int> CountPendingExportsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
        await _inner.CountPendingExportsAsync(tenantId, await NamesAsync(schemaNames, cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<DocumentEventRow>> GetDocumentEventsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions, CancellationToken cancellationToken = default) =>
        await FilterAsync(await _inner.GetDocumentEventsAsync(tenantId, from, to, actions, cancellationToken), r => r.SchemaName, cancellationToken);
}
