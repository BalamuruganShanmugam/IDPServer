using System.Security.Claims;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Monitoring;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>FR-011.4: Monitor and Analytics count only the caller's schemas; unclassified documents are always counted.</summary>
public sealed class ScopedMonitoringReadStoreTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private sealed class Caller(ClaimsPrincipal? principal) : ICallerPrincipalAccessor
    {
        public ClaimsPrincipal? Principal { get; } = principal;
    }

    private sealed class Scope(SchemaAccess access) : ICallerSchemaScope
    {
        public string? Asked { get; private set; }

        public Task<SchemaAccess> ForAsync(string permission, CancellationToken cancellationToken = default)
        {
            Asked = permission;
            return Task.FromResult(access);
        }
    }

    private sealed class Inner : IMonitoringReadStore
    {
        public IReadOnlyCollection<string>? ReceivedNames { get; private set; }

        public Task<IReadOnlyList<LiveDocumentCount>> CountLiveDocumentsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LiveDocumentCount>>(new[]
            {
                new LiveDocumentCount(DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, "Invoice", 2),
                new LiveDocumentCount(DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, "PO", 3),
                new LiveDocumentCount(DocumentStatus.Uploaded, ProcessingStage.ClassificationProcessing, null, 1),
            });

        public Task<IReadOnlyDictionary<DateTimeOffset, int>> CountReceivedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, TimeInterval interval, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default)
        {
            ReceivedNames = schemaNames;
            return Task.FromResult<IReadOnlyDictionary<DateTimeOffset, int>>(new Dictionary<DateTimeOffset, int>());
        }

        public Task<IReadOnlyDictionary<string, int>> CountSourcesAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

        public Task<IReadOnlyList<FinishedDocumentRow>> GetFinishedAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FinishedDocumentRow>>(Array.Empty<FinishedDocumentRow>());

        public Task<IReadOnlyList<DecidedReviewRow>> GetDecidedReviewsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DecidedReviewRow>>(Array.Empty<DecidedReviewRow>());

        public Task<IReadOnlyList<ProcessingRunRow>> GetProcessingRunsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProcessingRunRow>>(Array.Empty<ProcessingRunRow>());

        public Task<int> CountPendingExportsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyList<DocumentEventRow>> GetDocumentEventsAsync(Guid tenantId, DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<string> actions, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentEventRow>>(Array.Empty<DocumentEventRow>());
    }

    private static ClaimsPrincipal Analyst() =>
        new(new ClaimsIdentity(new[] { new Claim(AnalyticsPermissions.ClaimType, AnalyticsPermissions.Read) }, "test"));

    [Fact]
    public async Task Live_Counts_Keep_Only_Covered_Schemas_And_Unclassified()
    {
        var store = new ScopedMonitoringReadStore(new Inner(), new Caller(Analyst()), new Scope(SchemaAccess.Only(new[] { "invoice" })));
        var live = await store.CountLiveDocumentsAsync(Tenant);
        Assert.Equal(new[] { "Invoice", null }, live.Select(x => x.SchemaName).ToArray());
        Assert.True(store.Covers("Invoice"));
        Assert.False(store.Covers("PO"));
    }

    [Fact]
    public async Task Counts_Pass_The_Scope_To_The_Store()
    {
        var inner = new Inner();
        var scope = new Scope(SchemaAccess.Only(new[] { "PO" }));
        await new ScopedMonitoringReadStore(inner, new Caller(Analyst()), scope).CountReceivedAsync(Tenant, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, TimeInterval.Day);
        Assert.Equal(new[] { "PO" }, inner.ReceivedNames);
        Assert.Equal(AnalyticsPermissions.Read, scope.Asked);
    }

    [Fact]
    public async Task Caller_Without_Analytics_Uses_The_Union_Of_All_Scopes()
    {
        var scope = new Scope(SchemaAccess.All);
        var signedIn = new ClaimsPrincipal(new ClaimsIdentity(Array.Empty<Claim>(), "test"));
        var inner = new Inner();
        await new ScopedMonitoringReadStore(inner, new Caller(signedIn), scope).CountReceivedAsync(Tenant, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, TimeInterval.Day);
        Assert.Equal(PermissionScopes.Any, scope.Asked);
        Assert.Null(inner.ReceivedNames);
    }
}
