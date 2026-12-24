using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Connectors;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: exports waiting for a deleted destination stop at once and are never sent to another address.</summary>
public sealed class DeletedDestinationExportTests
{
    private static readonly Guid Tenant = new("00000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly InMemoryExportJobRepository _jobs = new();
    private readonly InMemoryExportEventRepository _events = new();
    private readonly InMemoryDeliveryAttemptRepository _attempts = new();
    private readonly InMemoryExportExecutionLock _lock = new();
    private readonly InMemoryIntegrationDestinationRepository _destinations = new();
    private readonly SchemaApi _schemaApi = new();
    private readonly Sender _sender = new();

    [Fact]
    public async Task Deleting_a_destination_stops_every_export_that_waits_for_it()
    {
        var (destination, other) = (await DestinationAsync(), await DestinationAsync());
        var (waiting, queued, kept) = (await JobAsync(destination), await JobAsync(destination, queued: true), await JobAsync(other));
        var delivered = await JobAsync(destination, queued: true);
        delivered.StartExecution(Now);
        delivered.MarkExported(Now);
        var removal = new DestinationRemovalService(_destinations, _jobs, _events, _lock);

        Assert.Equal(2, await removal.CountWaitingAsync(destination));
        Assert.Equal(2, await removal.DeleteAsync(destination));

        Assert.Null(await _destinations.GetByIdAsync(destination, Tenant));
        foreach (var job in new[] { waiting, queued })
        {
            Assert.Equal((ExportStatus.FailedPermanent, "Destination was deleted", 0), (job.Status, job.FailureReason, job.Attempts));
            Assert.Contains((await _events.GetByExportJobAsync(job.Id)), e => e.EventType == ExportEventTypes.MarkedPermanentFailure && e.Detail == "Destination was deleted");
        }

        Assert.Equal(ExportStatus.Pending, kept.Status);
        Assert.Equal(ExportStatus.Exported, delivered.Status);
    }

    [Fact]
    public async Task An_export_of_a_deleted_destination_is_stopped_without_an_attempt_and_not_sent_to_the_schemas_own_address()
    {
        await SchemaWithApiAddressAsync();
        var destination = await DestinationAsync();
        var job = await JobAsync(destination);
        await _destinations.DeleteAsync(destination, Tenant); // for example by another server, before the export was stopped

        await Scheduler().RunOnceAsync();

        Assert.Equal((ExportStatus.FailedPermanent, "Destination was deleted", 0), (job.Status, job.FailureReason, job.Attempts));
        Assert.Empty(_schemaApi.Requests);
        Assert.Equal(0, _sender.Sent);
    }

    [Fact]
    public async Task A_destination_deleted_while_its_export_starts_is_not_replaced_by_the_schemas_own_address()
    {
        await SchemaWithApiAddressAsync();
        var destination = await DestinationAsync();
        var job = await JobAsync(destination, queued: true);
        var deleting = new DeletesAfterFirstRead(_destinations);

        await Scheduler(deleting).RunOnceAsync();
        Assert.Empty(_schemaApi.Requests);
        await Scheduler(deleting).RunOnceAsync();

        Assert.Equal((ExportStatus.FailedPermanent, "Destination was deleted"), (job.Status, job.FailureReason));
        Assert.Empty(_schemaApi.Requests);
    }

    [Fact]
    public async Task A_failed_export_of_a_deleted_destination_cannot_be_retried()
    {
        var destination = await DestinationAsync();
        var job = await JobAsync(destination, queued: true);
        for (var i = 0; i < ExportJob.MaximumAttempts; i++)
        {
            job.StartExecution(Now);
            if (job.MarkFailed(Now, "ConnectorFailure") == ExportStatus.Failed) job.Queue(Now);
        }

        await _destinations.DeleteAsync(destination, Tenant);
        var refused = await Assert.ThrowsAsync<ExportStateException>(() => new ManualRetryService(_jobs, _events, destinations: _destinations).RetryAsync(job.Id, "u"));
        Assert.Contains("deleted", refused.Message);
        Assert.Equal(ExportStatus.FailedPermanent, job.Status);
    }

    [Fact]
    public async Task An_export_of_a_deleted_document_is_stopped_without_an_attempt_and_not_sent()
    {
        // The document was deleted by another server, or while the export was being created.
        var job = await JobAsync(await DestinationAsync(), queued: true);

        await Scheduler(documents: new BoldIdp.Infrastructure.InMemoryDocumentRepository()).RunOnceAsync();

        Assert.Equal((ExportStatus.FailedPermanent, "Document was deleted", 0), (job.Status, job.FailureReason, job.Attempts));
        Assert.Equal(0, _sender.Sent);
    }

    [Fact]
    public async Task A_stopped_export_of_a_deleted_document_cannot_be_retried()
    {
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var job = await JobAsync(await DestinationAsync(), queued: true);
        await Scheduler(documents: documents).RunOnceAsync();

        var refused = await Assert.ThrowsAsync<ExportStateException>(() => new ManualRetryService(_jobs, _events, destinations: _destinations, documents: documents).RetryAsync(job.Id, "u"));

        Assert.Contains("document was deleted", refused.Message);
        Assert.Equal(ExportStatus.FailedPermanent, job.Status);
        Assert.False((await new ExportQueryService(_jobs, _events, _attempts, documents, null, _destinations).ListAsync(1, 10, null, null)).Items.Single().CanRetry);
    }

    private ExportScheduler Scheduler(IIntegrationDestinationRepository? destinations = null, BoldIdp.Domain.IDocumentRepository? documents = null)
    {
        var from = destinations ?? _destinations;
        var executor = new ExportExecutor(_jobs, new InMemoryDeliveryRecordRepository(), _attempts, _events, _lock, new ExportMappingResolver(_packages), _schemaApi,
            new InMemoryConnectorCredentialProvider(), NullLogger<ExportExecutor>.Instance, null, from, new DestinationOperationsService(_sender, _sender, _sender), documents);
        return new ExportScheduler(_jobs, _events, executor, Options.Create(new ExportSchedulerOptions()), NullLogger<ExportScheduler>.Instance, null, from);
    }

    private async Task<Guid> DestinationAsync() => (await _destinations.CreateAsync(new IntegrationDestination
    {
        TenantId = Tenant,
        Name = "Webhook",
        DestinationType = IntegrationDestinationType.RESTWebhook,
        ConfigurationJson = "{\"url\":\"https://example.com/hook\",\"format\":\"JSON\"}",
        IsEnabled = true,
    })).Id;

    private async Task<ExportJob> JobAsync(Guid destination, bool queued = false)
    {
        var job = ExportJob.CreatePending(Guid.NewGuid(), "Invoice Processing", "pkg:CustomApi", "1.0.0", destination.ToString(), "corr", "{\"vendor\":\"ACME\"}", "HASH", "u", Now);
        if (queued) job.Queue(Now);
        await _jobs.SaveAsync(job);
        return job;
    }

    private readonly InMemorySchemaPackageRepository _packages = new(new NoPackages());

    private Task SchemaWithApiAddressAsync() => _packages.AddAsync(new SchemaPackage(
        new PackageMetadata(new PackageId("pkg"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), Now, Now, SchemaSource.System, true),
        "Invoice", "Invoice Processing", new SchemaDefinition("Invoice Processing", "Invoice", Array.Empty<FieldDefinition>()),
        new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(),
        [new MappingDefinition(MappingDestination.CustomApi, [new MappingEntryDefinition("Vendor", "vendor")], new ApiConfigurationDefinition("https://schema.example.com/api"))],
        Array.Empty<TestDefinition>()));

    private sealed class NoPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class SchemaApi : IDestinationConnector
    {
        public readonly List<string> Requests = [];
        public IReadOnlyList<string> ValidateConfiguration(ConnectorContext context) => [];
        public ConnectorRequest BuildRequest(ConnectorContext c) => new("POST", new Uri(c.EndpointUrl), new Dictionary<string, string>(), c.Payload, "application/json", c.ExportJobId, c.CorrelationId, TimeSpan.FromSeconds(5));
        public Task<ConnectorResponse> ExecuteAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request.Url.ToString());
            return Task.FromResult(new ConnectorResponse(200, "ok", false, TimeSpan.Zero));
        }

        public ConnectorResult ParseResponse(ConnectorResponse response) => ConnectorResult.Ok(200, response.Body, response.Duration);
    }

    /// <summary>Counts what is sent to saved destinations.</summary>
    private sealed class Sender : IRestDestinationDispatcher, IDatabaseDestinationDispatcher, ISftpDestinationDispatcher
    {
        public int Sent;
        public Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Sent++;
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }

        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>The destination is there for the check before the export starts and gone when the export is sent.</summary>
    private sealed class DeletesAfterFirstRead(IIntegrationDestinationRepository inner) : IIntegrationDestinationRepository
    {
        private int _reads;
        public Task<IntegrationDestination?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
            _reads++ == 0 ? inner.GetByIdAsync(id, tenantId, ct) : Task.FromResult<IntegrationDestination?>(null);
        public Task<bool> TryReplaceConfigurationAsync(Guid id, Guid tenantId, string expected, string replacement, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationDestination>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationDestination>> GetByTypeAsync(Guid tenantId, IntegrationDestinationType destinationType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<IntegrationDestination>> GetActiveAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IntegrationDestination> CreateAsync(IntegrationDestination destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IntegrationDestination> UpdateAsync(IntegrationDestination destination, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
