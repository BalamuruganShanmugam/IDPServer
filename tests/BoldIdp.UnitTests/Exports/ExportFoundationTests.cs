using BoldIdp.Application.Exports;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using BoldIdp.SharedKernel;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Exports;

public sealed class ExportFoundationTests
{
    private sealed class Fixture
    {
        public InMemoryExportJobRepository Jobs = new();
        public InMemoryReviewRepository Reviews = new();
        public BoldIdp.Infrastructure.InMemoryDocumentRepository Documents = new();
        public InMemorySchemaPackageRepository Packages = new(new EmptySource());
        public CreateExportJobHandler Handler => new(Jobs, Reviews, Documents, new ExportMappingResolver(Packages), new PayloadBuilder(), NullLogger<CreateExportJobHandler>.Instance);

        public async Task<ReviewCompleted> CompletedReviewAsync(string? schemaName)
        {
            var review = NewReview();
            review.AcquireLock(UserA, LockDuration, Now);
            review.Approve(UserA, ResolveAll(review), null, Array.Empty<string>(), Now);
            await Reviews.SaveAsync(review);
            var doc = new DocumentContext { Id = review.DocumentId, SchemaName = schemaName };
            await Documents.UpsertAsync(doc);
            return review.DomainEvents.OfType<ReviewCompleted>().Single();
        }

        public Task AddPackageAsync(params MappingDefinition[] mappings) => Packages.AddAsync(Package(mappings));
    }

    private sealed class EmptySource : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private static SchemaPackage Package(params MappingDefinition[] mappings) => new(
        new PackageMetadata(new PackageId("pkg-1"), new PackageVersion("1.2.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
        "Invoice", "Invoice Processing",
        // FR-7D.5: the export payload is shaped like this schema, so the fields the tests export must be in it.
        new SchemaDefinition("Invoice Processing", "Invoice",
        [
            new FieldDefinition("InvoiceNumber", FieldDataType.String, false, null, 1),
            new FieldDefinition("VendorName", FieldDataType.String, false, null, 2),
            new FieldDefinition("Memo", FieldDataType.String, false, null, 3),
        ]),
        new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), mappings, Array.Empty<TestDefinition>());

    private static MappingDefinition Api(params MappingEntryDefinition[] entries) =>
        new(MappingDestination.CustomApi, entries, new ApiConfigurationDefinition("https://example.com/api"));

    [Fact]
    public void ExportStatus_Has_Spec_Values_And_Serializes_By_Name()
    {
        Assert.Equal(["Pending", "Queued", "Exporting", "Exported", "Failed", "FailedPermanent"], Enum.GetNames<ExportStatus>());
        Assert.Equal("\"FailedPermanent\"", JsonSerializer.Serialize(ExportStatus.FailedPermanent));
        Assert.Equal(3, ExportJob.MaximumAttempts);
    }

    [Fact]
    public async Task ReviewCompleted_Creates_Pending_Job_With_Snapshot_And_Correlation()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("VendorName", "vendor"), new MappingEntryDefinition("Memo", "memo", defaultValue: "n/a")));
        var completed = await f.CompletedReviewAsync("Invoice Processing");
        CorrelationContext.Current = "corr-1";

        var job = await f.Handler.HandleAsync(completed);

        Assert.NotNull(job);
        Assert.Equal(ExportStatus.Pending, job!.Status);
        Assert.Equal("corr-1", job.CorrelationId);
        Assert.Equal("pkg-1:CustomApi", job.ExportMappingId);
        Assert.Equal("1.2.0", job.ExportMappingVersion);
        Assert.Equal("pkg-1:CustomApi", job.DestinationId);
        Assert.Equal(completed.DocumentId, job.DocumentId);
        Assert.Equal(0, job.Attempts);
        Assert.Contains("\"vendor\":\"ACME\"", job.PayloadSnapshot);
        Assert.Contains("\"memo\":\"n/a\"", job.PayloadSnapshot);
        Assert.Equal(64, job.PayloadHash.Length);
        Assert.Same(job, await f.Jobs.GetAsync(job.Id));
    }

    [Fact]
    public async Task Replayed_ReviewCompleted_Does_Not_Duplicate_Job()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("VendorName", "vendor")));
        var completed = await f.CompletedReviewAsync("Invoice Processing");
        var first = await f.Handler.HandleAsync(completed);
        var second = await f.Handler.HandleAsync(completed);
        Assert.Same(first, second);
        Assert.Single(await f.Jobs.GetAllAsync());
    }

    [Fact]
    public async Task Saved_destinations_each_get_a_structured_job_without_a_schema_mapping_paused_ones_too_and_replay_adds_none()
    {
        var f = new Fixture();
        var repo = new BoldIdp.Infrastructure.Repositories.InMemoryIntegrationDestinationRepository();
        var tenant = new Guid("00000000-0000-0000-0000-000000000001");
        var db = await repo.CreateAsync(new BoldIdp.Domain.Integrations.IntegrationDestination { TenantId = tenant, Name = "Warehouse", DestinationType = BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase, ConfigurationJson = "{}", IsEnabled = true });
        await repo.CreateAsync(new BoldIdp.Domain.Integrations.IntegrationDestination { TenantId = tenant, Name = "Off", DestinationType = BoldIdp.Domain.Integrations.IntegrationDestinationType.SFTP, ConfigurationJson = "{}", IsEnabled = false });
        var handler = new CreateExportJobHandler(f.Jobs, f.Reviews, f.Documents, new ExportMappingResolver(f.Packages), new PayloadBuilder(), NullLogger<CreateExportJobHandler>.Instance, null, repo);
        await f.AddPackageAsync(); // a schema package with no export mapping
        var completed = await f.CompletedReviewAsync("Invoice Processing");

        var job = await handler.HandleAsync(completed);
        await handler.HandleAsync(completed);

        // The paused destination gets its export too; it stays Pending until the destination is resumed (the scheduler holds it).
        var all = await f.Jobs.GetAllAsync();
        Assert.Equal(2, all.Count);
        Assert.All(all, j => Assert.Equal(ExportStatus.Pending, j.Status));
        var only = all.Single(j => j.DestinationId == db.Id.ToString());
        Assert.Same(job, only);
        Assert.Contains("\"VendorName\":\"ACME\"", only.PayloadSnapshot);
        Assert.Contains("\"Memo\":null", only.PayloadSnapshot); // every schema field is present
    }

    [Fact]
    public async Task Without_a_destination_or_mapping_no_export_is_created()
    {
        var f = new Fixture();
        Assert.Null(await f.Handler.HandleAsync(await f.CompletedReviewAsync("Unknown Schema")));
        Assert.Empty(await f.Jobs.GetAllAsync());
    }

    [Fact]
    public async Task Without_a_destination_an_approved_document_is_not_a_failed_export_and_can_be_sent_later()
    {
        var f = new Fixture();
        await f.AddPackageAsync(new MappingDefinition(MappingDestination.SAP, [new MappingEntryDefinition("VendorName", "vendor")]));
        var completed = await f.CompletedReviewAsync("Invoice Processing");
        Assert.Null(await f.Handler.HandleAsync(completed));
        Assert.Empty(await f.Jobs.GetAllAsync());

        // A destination is saved afterwards: the document can be exported to it, once.
        var repo = new BoldIdp.Infrastructure.Repositories.InMemoryIntegrationDestinationRepository();
        await repo.CreateAsync(new BoldIdp.Domain.Integrations.IntegrationDestination { TenantId = new Guid("00000000-0000-0000-0000-000000000001"), Name = "Warehouse", DestinationType = BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase, ConfigurationJson = "{}", IsEnabled = true });
        var handler = new CreateExportJobHandler(f.Jobs, f.Reviews, f.Documents, new ExportMappingResolver(f.Packages), new PayloadBuilder(), NullLogger<CreateExportJobHandler>.Instance, null, repo);
        Assert.Equal(ExportStatus.Pending, (await handler.ExportApprovedAsync(completed.DocumentId, null, null))!.Status);
        Assert.Null(await handler.ExportApprovedAsync(completed.DocumentId, null, null));
        Assert.Single(await f.Jobs.GetAllAsync());
    }

    [Fact]
    public async Task Invalid_Configuration_Creates_FailedPermanent_Job()
    {
        var f = new Fixture();
        await f.AddPackageAsync(new MappingDefinition(MappingDestination.CustomApi, [new MappingEntryDefinition("VendorName", "vendor")], new ApiConfigurationDefinition(null)));
        var job = await f.Handler.HandleAsync(await f.CompletedReviewAsync("Invoice Processing"));
        Assert.Equal(ExportStatus.FailedPermanent, job!.Status);
        Assert.Equal(ExportFailureReasons.ConfigurationInvalid, job.FailureReason);
    }

    [Fact]
    public async Task Unsupported_Transform_Is_MappingValidationFailure()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("VendorName", "vendor", MappingTransform.Lookup)));
        var job = await f.Handler.HandleAsync(await f.CompletedReviewAsync("Invoice Processing"));
        Assert.Equal(ExportStatus.FailedPermanent, job!.Status);
        Assert.Equal(ExportFailureReasons.MappingValidationFailure, job.FailureReason);
    }

    [Fact]
    public async Task Required_Field_Without_Value_Is_MappingValidationFailure()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("NoSuchField", "x", required: true)));
        var job = await f.Handler.HandleAsync(await f.CompletedReviewAsync("Invoice Processing"));
        Assert.Equal(ExportFailureReasons.MappingValidationFailure, job!.FailureReason);
    }

    [Fact]
    public async Task Processor_Routes_ReviewCompleted_To_Export_Handler_And_Other_Events_Unchanged()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("VendorName", "vendor")));
        var completed = await f.CompletedReviewAsync("Invoice Processing");
        var processor = new ReviewEventProcessor(f.Reviews, new InMemoryProcessingJobRepository(), null!, NullLogger<ReviewEventProcessor>.Instance, f.Handler);

        await processor.ProcessAsync(completed, default);

        Assert.Single(await f.Jobs.GetAllAsync());
    }

    [Fact]
    public async Task Repository_Queries_By_Document_And_Status()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("VendorName", "vendor")));
        var job = await f.Handler.HandleAsync(await f.CompletedReviewAsync("Invoice Processing"));
        Assert.Single(await f.Jobs.GetByDocumentAsync(job!.DocumentId));
        Assert.Single(await f.Jobs.GetByStatusAsync(ExportStatus.Pending));
        Assert.Empty(await f.Jobs.GetByStatusAsync(ExportStatus.Exported));
    }

    [Fact]
    public async Task CorrelationId_From_The_Published_Event_Is_Kept_On_The_Job()
    {
        var f = new Fixture();
        await f.AddPackageAsync(Api(new MappingEntryDefinition("InvoiceNumber", "invoiceNo")));
        var completed = (await f.CompletedReviewAsync("Invoice Processing")) with { CorrelationId = "request-corr-1" };
        var job = await f.Handler.HandleAsync(completed);
        Assert.Equal("request-corr-1", job!.CorrelationId);
    }
}
