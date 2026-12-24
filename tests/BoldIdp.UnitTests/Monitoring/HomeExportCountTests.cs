using BoldIdp.Application.Monitoring;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Monitoring.MonitoringSeed;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>BUG-0026: the Home Export count covers successfully exported documents, manual and auto approved alike.</summary>
public sealed class HomeExportCountTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static ExportJob Job(Guid documentId, bool succeeded)
    {
        var job = ExportJob.CreatePending(documentId, "Invoice Processing", "map", "1", "dest", "c", "{}", "h", "test", Now);
        if (succeeded)
        {
            job.Queue(Now);
            job.StartExecution(Now);
            job.MarkExported(Now);
        }

        return job;
    }

    [Fact]
    public async Task Counts_Exported_Documents_Once_Manual_And_Auto_Approved_And_Skips_Unfinished_Exports()
    {
        var documents = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var exports = new InMemoryExportJobRepository();
        var manual = Document(TenantA, Now.AddMinutes(-5), DocumentStatus.Completed, ProcessingStage.Approved, name: "manual.pdf");
        var auto = Document(TenantA, Now.AddMinutes(-4), DocumentStatus.Completed, ProcessingStage.ExtractionCompleted, name: "auto.pdf");
        var waiting = Document(TenantA, Now.AddMinutes(-3), DocumentStatus.Completed, ProcessingStage.Approved, name: "waiting.pdf");
        var noJob = Document(TenantA, Now.AddMinutes(-2), DocumentStatus.Completed, ProcessingStage.Approved, name: "no-job.pdf");
        foreach (var d in new[] { manual, auto, waiting, noJob }) await documents.UpsertAsync(d);
        await exports.SaveAsync(Job(manual.Id, true));
        await exports.SaveAsync(Job(manual.Id, true));
        await exports.SaveAsync(Job(auto.Id, true));
        await exports.SaveAsync(Job(waiting.Id, false));
        var store = new RepositoryMonitoringReadStore(documents, new InMemoryReviewRepository(), new InMemoryProcessingJobRepository(), exports);

        Assert.Equal(2, await store.CountPendingExportsAsync(TenantA));
    }
}
