using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Exports;

/// <summary>
/// A paused destination holds its exports instead of failing them, and a failed export that never had a payload can be retried by
/// building it again from the approved review.
/// </summary>
public sealed class PausedDestinationExportTests
{
    private static readonly Guid DestinationTenant = new("00000000-0000-0000-0000-000000000001");

    private sealed class Documents : IDocumentRepository
    {
        private readonly Dictionary<Guid, DocumentContext> _items = new();
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(_items.Values.ToList());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { _items[document.Id] = document; return Task.CompletedTask; }
    }

    private sealed class NoPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class Rest : IRestDestinationDispatcher
    {
        public int Sent;
        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default)
        {
            Sent++;
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }
    }

    private sealed class Unused : IDatabaseDestinationDispatcher, ISftpDestinationDispatcher
    {
        public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>The schema-package API route: never used here, every export goes to a saved destination.</summary>
    private sealed class NoConnector : BoldIdp.Application.Exports.Connectors.IDestinationConnector
    {
        public IReadOnlyList<string> ValidateConfiguration(BoldIdp.Application.Exports.Connectors.ConnectorContext context) => throw new NotSupportedException();
        public BoldIdp.Application.Exports.Connectors.ConnectorRequest BuildRequest(BoldIdp.Application.Exports.Connectors.ConnectorContext context) => throw new NotSupportedException();
        public Task<BoldIdp.Application.Exports.Connectors.ConnectorResponse> ExecuteAsync(BoldIdp.Application.Exports.Connectors.ConnectorRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public BoldIdp.Application.Exports.Connectors.ConnectorResult ParseResponse(BoldIdp.Application.Exports.Connectors.ConnectorResponse response) => throw new NotSupportedException();
    }

    private sealed class Env
    {
        public readonly InMemoryExportJobRepository Jobs = new();
        public readonly InMemoryExportEventRepository Events = new();
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly Documents Docs = new();
        public readonly InMemorySchemaPackageRepository Packages = new(new NoPackages());
        public readonly InMemoryIntegrationDestinationRepository Destinations = new();
        public readonly Rest Rest = new();
        public readonly CreateExportJobHandler Handler;
        public readonly ExportScheduler Scheduler;

        public Env()
        {
            var unused = new Unused();
            var operations = new DestinationOperationsService(Rest, unused, unused);
            Handler = new CreateExportJobHandler(Jobs, Reviews, Docs, new ExportMappingResolver(Packages), new PayloadBuilder(), NullLogger<CreateExportJobHandler>.Instance, null, Destinations);
            var executor = new ExportExecutor(Jobs, new InMemoryDeliveryRecordRepository(), new InMemoryDeliveryAttemptRepository(), Events, new InMemoryExportExecutionLock(),
                new ExportMappingResolver(Packages), new NoConnector(), new BoldIdp.Infrastructure.Connectors.InMemoryConnectorCredentialProvider(),
                NullLogger<ExportExecutor>.Instance, null, Destinations, operations);
            Scheduler = new ExportScheduler(Jobs, Events, executor, Options.Create(new ExportSchedulerOptions()), NullLogger<ExportScheduler>.Instance, null, Destinations);
        }

        public async Task<IntegrationDestination> RestDestinationAsync(bool enabled) => await Destinations.CreateAsync(new IntegrationDestination
        {
            TenantId = DestinationTenant, Name = "Webhook", DestinationType = IntegrationDestinationType.RESTWebhook,
            ConfigurationJson = "{\"url\":\"https://example.com/hook\",\"format\":\"JSON\"}", IsEnabled = enabled,
        });

        public async Task SchemaAsync() => await Packages.AddAsync(new SchemaPackage(
            new PackageMetadata(new PackageId("pkg"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
            "Invoice", "Invoice Processing", new SchemaDefinition("Invoice Processing", "Invoice", [new FieldDefinition("VendorName", FieldDataType.String, false, null, 1)]),
            new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), [], Array.Empty<TestDefinition>()));

        public async Task<ReviewCompleted> ApprovedAsync()
        {
            var review = NewReview();
            review.AcquireLock(UserA, LockDuration, Now);
            review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now);
            await Reviews.SaveAsync(review);
            await Docs.UpsertAsync(new DocumentContext { Id = review.DocumentId, SchemaName = "Invoice Processing" });
            return review.DomainEvents.OfType<ReviewCompleted>().Single();
        }
    }

    [Fact]
    public async Task A_paused_destination_holds_the_export_and_sends_it_when_resumed()
    {
        var e = new Env();
        await e.SchemaAsync();
        var destination = await e.RestDestinationAsync(enabled: false);

        var job = await e.Handler.HandleAsync(await e.ApprovedAsync());

        // Created with its payload, for the paused destination, instead of failing with "destination missing".
        Assert.NotNull(job);
        Assert.Equal(destination.Id.ToString(), job!.DestinationId);
        Assert.False(string.IsNullOrEmpty(job.PayloadSnapshot));

        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Pending, (await e.Jobs.GetAsync(job.Id))!.Status);
        Assert.Equal(0, e.Rest.Sent);

        destination.IsEnabled = true;
        await e.Destinations.UpdateAsync(destination);
        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Exported, (await e.Jobs.GetAsync(job.Id))!.Status);
        Assert.Equal(1, e.Rest.Sent);
    }

    [Fact]
    public async Task A_queued_export_waits_without_using_an_attempt_while_its_destination_is_paused()
    {
        var e = new Env();
        await e.SchemaAsync();
        var destination = await e.RestDestinationAsync(enabled: true);
        var job = await e.Handler.HandleAsync(await e.ApprovedAsync());
        job!.Queue(DateTimeOffset.UtcNow);
        await e.Jobs.SaveAsync(job);

        destination.IsEnabled = false;
        await e.Destinations.UpdateAsync(destination);
        await e.Scheduler.RunOnceAsync();

        var held = (await e.Jobs.GetAsync(job.Id))!;
        Assert.Equal((ExportStatus.Queued, 0), (held.Status, held.Attempts));
    }

    [Fact]
    public async Task Retrying_an_export_that_never_had_a_payload_builds_it_again_for_the_destinations_saved_now()
    {
        var e = new Env();
        await e.SchemaAsync();
        var completed = await e.ApprovedAsync();
        // Before: no destination was available, so the export failed without a payload.
        var failed = ExportJob.CreateFailedPermanent(completed.DocumentId, "Invoice Processing", null, null, null, "corr-1", ExportFailureReasons.DestinationMissing, "u", DateTimeOffset.UtcNow);
        await e.Jobs.SaveAsync(failed);
        var retry = new ManualRetryService(e.Jobs, e.Events, null, e.Handler);

        var none = await Assert.ThrowsAsync<ExportStateException>(() => retry.RetryAsync(failed.Id, UserA.ToString()));
        Assert.Contains("no destination to export to", none.Message);

        var destination = await e.RestDestinationAsync(enabled: true);
        var result = await retry.RetryAsync(failed.Id, UserA.ToString());

        Assert.Equal(ExportStatus.Pending, result.Status);
        var rebuilt = (await e.Jobs.GetByDocumentAsync(completed.DocumentId)).Single(j => j.Id != failed.Id);
        Assert.Equal(destination.Id.ToString(), rebuilt.DestinationId);
        Assert.Contains("VendorName", rebuilt.PayloadSnapshot);
        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Exported, (await e.Jobs.GetAsync(rebuilt.Id))!.Status);
    }
}
