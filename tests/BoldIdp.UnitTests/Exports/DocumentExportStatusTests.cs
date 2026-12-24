using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Exports;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: the export status of a document, sent with the document so everyone who sees the document sees it.</summary>
public sealed class DocumentExportStatusTests
{
    private static readonly Guid Tenant = new("00000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private readonly InMemoryExportJobRepository _jobs = new();
    private readonly InMemoryIntegrationDestinationRepository _destinations = new();
    private readonly Guid _document = Guid.NewGuid();

    // One letter per destination: D delivered, F failed, W waiting (will be sent), S being sent, P paused, X deleted after delivery, Y deleted while waiting.
    [Theory]
    [InlineData("", "NotExported", 0, 0, 0, 0)]
    [InlineData("D", "Exported", 1, 0, 0, 0)]
    [InlineData("DD", "Exported", 2, 0, 0, 0)]
    [InlineData("F", "ExportFailed", 0, 1, 0, 0)]
    [InlineData("FF", "ExportFailed", 0, 2, 0, 0)]
    [InlineData("DF", "PartlyExported", 1, 1, 0, 0)]
    [InlineData("DP", "PartlyExported", 1, 0, 1, 0)]
    [InlineData("DDFP", "PartlyExported", 2, 1, 1, 0)]
    [InlineData("P", "Waiting", 0, 0, 1, 0)]
    [InlineData("FP", "Waiting", 0, 1, 1, 0)]
    [InlineData("W", "Exporting", 0, 0, 0, 1)]
    [InlineData("S", "Exporting", 0, 0, 0, 1)]
    [InlineData("DFPW", "Exporting", 1, 1, 1, 1)]
    [InlineData("DX", "Exported", 1, 0, 0, 0)]
    [InlineData("FX", "ExportFailed", 0, 1, 0, 0)]
    [InlineData("X", "Exported", 1, 0, 0, 0)]
    [InlineData("Y", "ExportFailed", 0, 1, 0, 0)]
    [InlineData("DY", "Exported", 1, 0, 0, 0)]
    public async Task The_status_and_the_counts(string destinations, string status, int delivered, int failed, int paused, int sending)
    {
        foreach (var kind in destinations) await SeedAsync(kind);
        var shown = await StatusAsync();
        Assert.Equal((status, delivered, failed, paused, sending, delivered + failed + paused + sending),
            (shown.Status, shown.Delivered, shown.Failed, shown.Paused, shown.Sending, shown.Total));
    }

    [Fact]
    public async Task The_badge_opens_the_failed_export_and_retry_is_offered_only_when_it_can_work()
    {
        await SeedAsync('D');
        var failed = await SeedAsync('F');
        var shown = await StatusAsync();
        Assert.Equal((failed.Id, true), (shown.ExportId, shown.CanRetry));
    }

    [Fact]
    public async Task An_export_stopped_by_a_deleted_destination_offers_no_retry()
    {
        await SeedAsync('Y');
        Assert.False((await StatusAsync()).CanRetry);
    }

    [Fact]
    public async Task An_error_without_a_destination_counts_until_a_later_export_replaces_it()
    {
        await _jobs.SaveAsync(ExportJob.CreateFailedPermanent(_document, "s", null, null, null, "c", "DestinationMissing", "u", Now.AddMinutes(-5)));
        Assert.Equal(("ExportFailed", true), ((await StatusAsync()).Status, (await StatusAsync()).CanRetry));
        await SeedAsync('D');
        Assert.Equal("Exported", (await StatusAsync()).Status);
    }

    [Fact]
    public async Task The_document_list_carries_the_status_even_when_more_than_100_newer_exports_exist()
    {
        await SeedAsync('F');
        for (var i = 0; i < 120; i++) await _jobs.SaveAsync(New(Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(1)));
        var documents = new Documents(new DocumentContext { Id = _document, TenantId = Tenant, Status = DocumentStatus.Completed });

        var list = await new GetDocumentRepositoryQueryHandler(documents, new InMemoryReviewRepository(), null, Statuses()).Handle(new GetDocumentRepositoryQuery(Tenant), default);

        Assert.Equal("ExportFailed", Assert.Single(list.Data!.Items).Export!.Status);
    }

    [Fact]
    public async Task The_document_page_carries_the_status()
    {
        await SeedAsync('D');
        await SeedAsync('F');
        var documents = new Documents(new DocumentContext { Id = _document, TenantId = Tenant, Status = DocumentStatus.Completed });

        var page = await new GetDocumentViewerWorkspaceQueryHandler(documents, Statuses()).Handle(new GetDocumentViewerWorkspaceQuery(_document, "u", Tenant, true), default);

        Assert.Equal("PartlyExported", page.Data!.Metadata.Export?.Status);
    }

    [Fact]
    public async Task Deliveries_show_the_name_of_the_destination_and_say_when_it_was_deleted()
    {
        await SeedAsync('D');
        await SeedAsync('Y');
        var queries = new ExportQueryService(_jobs, new InMemoryExportEventRepository(), new InMemoryDeliveryAttemptRepository(), new Documents(), null, _destinations);
        var items = (await queries.ListAsync(1, 10, null, _document)).Items;
        Assert.Equal(["Deleted destination", "ERP D"], items.Select(i => i.DestinationName).Order());
        var stopped = await queries.GetAsync(items.Single(i => i.DestinationName == "Deleted destination").Id);
        Assert.Equal(("Deleted destination", false), (stopped.Destination.Name, stopped.CanRetry));
        Assert.All(items, i => Assert.False(i.CanRetry));
    }

    private DocumentExportStatuses Statuses() => new(_jobs, _destinations);

    private async Task<BoldIdp.Contracts.Documents.DocumentExportDto> StatusAsync() => await Statuses().ForAsync(_document);

    private static ExportJob New(Guid document, Guid destination, DateTimeOffset at) => ExportJob.CreatePending(document, "s", "m", "1", destination.ToString(), "c", "{}", "h", "u", at);

    private async Task<ExportJob> SeedAsync(char kind)
    {
        var destination = await _destinations.CreateAsync(new IntegrationDestination { TenantId = Tenant, Name = $"ERP {kind}", DestinationType = IntegrationDestinationType.RESTWebhook, ConfigurationJson = "{}", IsEnabled = kind != 'P' });
        var job = New(_document, destination.Id, Now);
        if (kind is not ('P' or 'W' or 'Y')) { job.Queue(Now); job.StartExecution(Now); }
        if (kind is 'D' or 'X') job.MarkExported(Now);
        for (var i = 1; kind == 'F' && job.MarkFailed(Now, "ConnectorFailure") == ExportStatus.Failed; i++) { job.Queue(Now); job.StartExecution(Now); }
        if (kind == 'Y') job.StopDestinationDeleted(Now);
        await _jobs.SaveAsync(job);
        if (kind is 'X' or 'Y') await _destinations.DeleteAsync(destination.Id, Tenant);
        return job;
    }

    private sealed class Documents(params DocumentContext[] items) : IDocumentRepository
    {
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(items.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(items);
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
