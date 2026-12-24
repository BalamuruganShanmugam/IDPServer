using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using Xunit;
using static BoldIdp.UnitTests.Monitoring.MonitoringSeed;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>FEAT-0001 R7.1, R7.2: the additive stage, from and to filters on GET /documents (Monitor > Transactions).</summary>
public sealed class DocumentListFilterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static async Task<GetDocumentsQueryHandler> HandlerAsync()
    {
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        await documents.UpsertAsync(Document(TenantA, Now.AddHours(-1), DocumentStatus.Processing, ProcessingStage.ExtractionProcessing, name: "extract.pdf"));
        await documents.UpsertAsync(Document(TenantA, Now.AddDays(-3), DocumentStatus.ReviewRequired, ProcessingStage.ExtractionCompleted, name: "review.pdf"));
        await documents.UpsertAsync(Document(TenantA, Now.AddDays(-10), DocumentStatus.Uploaded, ProcessingStage.Registered, name: "old.pdf"));
        await documents.UpsertAsync(Document(TenantA, Now.AddMinutes(-5), DocumentStatus.Completed, ProcessingStage.Approved, schema: "Bank Statements", name: "done.pdf"));
        return new GetDocumentsQueryHandler(documents);
    }

    private static async Task<string[]> NamesAsync(GetDocumentsQuery query) =>
        (await (await HandlerAsync()).Handle(query, default)).Data!.Select(d => d.DisplayFileName).ToArray();

    [Fact]
    public async Task Existing_Calls_Are_Unchanged()
    {
        Assert.Equal(new[] { "done.pdf", "extract.pdf", "review.pdf", "old.pdf" }, await NamesAsync(new GetDocumentsQuery()));
        Assert.Equal(new[] { "done.pdf" }, await NamesAsync(new GetDocumentsQuery(Schema: "Bank Statements")));
        Assert.Equal(new[] { "extract.pdf", "old.pdf" }, await NamesAsync(new GetDocumentsQuery("Processing")));
    }

    [Theory]
    [InlineData("Extract", "extract.pdf")]
    [InlineData("review", "review.pdf")]
    [InlineData("Ingest", "old.pdf")]
    public async Task Stage_Filter_Uses_The_Pipeline_Stage(string stage, string expected) =>
        Assert.Equal(new[] { expected }, await NamesAsync(new GetDocumentsQuery(Stage: stage)));

    [Fact]
    public async Task Export_Stage_Lists_Only_Successfully_Exported_Documents()
    {
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var exports = new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportJobRepository();
        var noJob = Document(TenantA, Now.AddMinutes(-5), DocumentStatus.Completed, ProcessingStage.Approved, name: "no-job.pdf");
        var pending = Document(TenantA, Now.AddMinutes(-4), DocumentStatus.Completed, ProcessingStage.Approved, name: "pending.pdf");
        var exported = Document(TenantA, Now.AddMinutes(-3), DocumentStatus.Completed, ProcessingStage.Approved, name: "exported.pdf");
        foreach (var d in new[] { noJob, pending, exported }) await documents.UpsertAsync(d);
        await exports.SaveAsync(ExportJob.CreatePending(pending.Id, "Invoice Processing", "map", "1", "dest", "c", "{}", "h", "test", Now));
        var done = ExportJob.CreatePending(exported.Id, "Invoice Processing", "map", "1", "dest", "c", "{}", "h", "test", Now);
        done.Queue(Now);
        done.StartExecution(Now);
        done.MarkExported(Now);
        await exports.SaveAsync(done);
        var handler = new GetDocumentsQueryHandler(documents, exportJobs: exports);

        var names = (await handler.Handle(new GetDocumentsQuery(Stage: "Export"), default)).Data!.Select(d => d.DisplayFileName).ToArray();

        Assert.Equal(new[] { "exported.pdf" }, names);
    }

    [Fact]
    public async Task Period_Filter_Keeps_Uploads_Inside_From_And_To()
    {
        Assert.Equal(new[] { "done.pdf", "extract.pdf" }, await NamesAsync(new GetDocumentsQuery(From: Now.AddDays(-1))));
        Assert.Equal(new[] { "review.pdf" }, await NamesAsync(new GetDocumentsQuery(From: Now.AddDays(-7), To: Now.AddDays(-1))));
    }
}

/// <summary>FEAT-0001 R4.3: failed documents carry the last recorded error as their failure reason.</summary>
public sealed class DocumentFailureReasonTests
{
    [Fact]
    public void Failed_Document_Reports_The_Newest_Error_Message()
    {
        var document = Document(TenantA, DateTimeOffset.UtcNow, DocumentStatus.Failed, ProcessingStage.Failed);
        document.AddAudit(HistoryEventTypes.OcrFailed, metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = "old" }, occurredAtUtc: DateTimeOffset.UtcNow.AddMinutes(-5));
        document.AddAudit(HistoryEventTypes.ExtractionFailed, metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = "Engine timed out" });
        Assert.Equal("Engine timed out", BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToInboxItemDto(document).FailureReason);
    }

    [Fact]
    public void Failure_Reason_Falls_Back_To_The_Event_Label_And_Is_Null_Unless_Failed()
    {
        var failed = Document(TenantA, DateTimeOffset.UtcNow, DocumentStatus.Failed, ProcessingStage.Failed);
        failed.AddAudit(HistoryEventTypes.WorkflowFailed);
        Assert.Equal("Workflow Failed", BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToInboxItemDto(failed).FailureReason);

        var running = Document(TenantA, DateTimeOffset.UtcNow, DocumentStatus.Processing, ProcessingStage.OCRProcessing);
        running.AddAudit(HistoryEventTypes.OcrFailed);
        Assert.Null(BoldIdp.Application.MappingProfiles.DocumentMappingProfile.ToInboxItemDto(running).FailureReason);
    }
}
