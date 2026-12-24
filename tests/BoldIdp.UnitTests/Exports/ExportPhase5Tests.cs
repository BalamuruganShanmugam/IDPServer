using BoldIdp.Application.Exports;
using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

public sealed class ExportPhase5Tests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);

    private sealed class Env
    {
        public InMemoryExportJobRepository Jobs = new();
        public InMemoryDeliveryAttemptRepository Attempts = new();
        public InMemoryExportEventRepository Events = new();
        public BoldIdp.Infrastructure.InMemoryDocumentRepository Documents = new();
        public ExportQueryService Queries => new(Jobs, Events, Attempts, Documents);
        public ExportMonitor Monitor => new(Jobs, Attempts);

        public async Task<(DocumentContext Doc, ExportJob Job)> SeedAsync(DateTimeOffset? at = null)
        {
            var doc = new DocumentContext { Id = Guid.NewGuid(), OriginalFileName = "invoice.pdf", Status = DocumentStatus.Completed };
            await Documents.UpsertAsync(doc);
            var job = ExportJob.CreatePending(doc.Id, "Invoice", "pkg:CustomApi", "1.0.0", "pkg:CustomApi", "corr-1", "{\"a\":\"b\"}", "HASH", "u", at ?? T0);
            await Jobs.SaveAsync(job);
            return (doc, job);
        }

        public Task AttemptAsync(ExportJob job, int n, bool ok, int ms = 100) =>
            Attempts.AddAsync(new DeliveryAttempt(Guid.NewGuid(), job.Id, Guid.NewGuid(), n, job.CorrelationId, T0.AddMinutes(n), T0.AddMinutes(n).AddMilliseconds(ms), TimeSpan.FromMilliseconds(ms), "{}", "", ok ? "200" : "500", ok ? "Succeeded" : "Failed", ok ? null : "boom"));
    }

    [Fact]
    public async Task Auditing_Repository_Writes_Export_Events_To_Export_History_And_Document_Trail()
    {
        var e = new Env();
        var (doc, job) = await e.SeedAsync();
        var audited = new AuditingExportEventRepository(e.Events, e.Jobs, e.Documents, NullLogger<AuditingExportEventRepository>.Instance);

        foreach (var type in new[] { ExportEventTypes.Queued, ExportEventTypes.Started, ExportEventTypes.Succeeded })
            await audited.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, type, "corr-1", T0));

        Assert.Equal(["ExportQueued", "ExportStarted", "ExportSucceeded"], (await e.Events.GetByExportJobAsync(job.Id)).Select(x => x.EventType));
        var trail = (await e.Documents.GetByIdAsync(doc.Id))!.AuditTrail.Select(a => a.Action).ToList();
        Assert.Equal(["ExportQueued", "ExportStarted", "ExportSucceeded"], trail);
        Assert.Equal(DocumentStatus.Completed, (await e.Documents.GetByIdAsync(doc.Id))!.Status); // AC-OWN: export never changes the document
    }

    [Fact]
    public async Task Auditing_Repository_Never_Fails_The_Export_When_The_Document_Is_Missing()
    {
        var e = new Env();
        var job = ExportJob.CreatePending(Guid.NewGuid(), "s", "m", "1", "d", "c", "{}", "h", "u", T0);
        await e.Jobs.SaveAsync(job);
        var audited = new AuditingExportEventRepository(e.Events, e.Jobs, e.Documents, NullLogger<AuditingExportEventRepository>.Instance);
        await audited.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.Queued, "c", T0));
        Assert.Single(await e.Events.GetByExportJobAsync(job.Id));
    }

    [Fact]
    public void All_Export_Event_Types_Are_In_The_History_Catalogue()
    {
        foreach (var type in new[] { "ExportQueued", "ExportStarted", "ExportSucceeded", "ExportFailed", "ExportMarkedPermanentFailure", "ExportManualRetryRequested", "ExportManualRetryStarted" })
            Assert.True(HistoryEventTypes.Catalogue.ContainsKey(type), type);
    }

    [Fact]
    public async Task List_Filters_Pages_And_Rejects_Unknown_Status()
    {
        var e = new Env();
        for (var i = 0; i < 3; i++) await e.SeedAsync(T0.AddMinutes(i));
        var page = await e.Queries.ListAsync(1, 2, null, null);
        Assert.Equal(3, page.Total);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal("invoice.pdf", page.Items[0].DocumentName);
        Assert.True(page.Items[0].UpdatedOn >= page.Items[1].UpdatedOn || page.Items[0].CreatedOn >= page.Items[1].CreatedOn);
        Assert.Empty((await e.Queries.ListAsync(1, 10, "Exported", null)).Items);
        Assert.Equal(3, (await e.Queries.ListAsync(1, 10, "pending", null)).Items.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => e.Queries.ListAsync(1, 10, "bogus", null));
        Assert.Equal(100, (await e.Queries.ListAsync(1, 5000, null, null)).PageSize);
    }

    [Fact]
    public async Task Details_History_And_Attempts_Are_Returned_In_Order_With_Snapshot()
    {
        var e = new Env();
        var (_, job) = await e.SeedAsync();
        await e.Events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, "ExportStarted", "corr-1", T0.AddMinutes(2)));
        await e.Events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, "ExportQueued", "corr-1", T0.AddMinutes(1)));
        await e.AttemptAsync(job, 2, true);
        await e.AttemptAsync(job, 1, false);

        var details = await e.Queries.GetAsync(job.Id);
        Assert.Equal("pkg:CustomApi", details.Mapping.Id);
        Assert.Equal("1.0.0", details.Mapping.Version);
        Assert.Equal(3, details.MaximumAttempts);
        Assert.Equal(["ExportQueued", "ExportStarted"], (await e.Queries.GetHistoryAsync(job.Id)).Events.Select(x => x.Event));

        var attempts = await e.Queries.GetAttemptsAsync(job.Id);
        Assert.Equal([1, 2], attempts.Attempts.Select(a => a.AttemptNumber));
        Assert.Equal("{\"a\":\"b\"}", attempts.PayloadSnapshot); // AC-PAY-003
        Assert.All(attempts.Attempts, a => Assert.Equal("corr-1", a.CorrelationId));

        await Assert.ThrowsAsync<ExportNotFoundException>(() => e.Queries.GetAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<ExportNotFoundException>(() => e.Queries.GetHistoryAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<ExportNotFoundException>(() => e.Queries.GetAttemptsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Document_Export_Status_Reports_Document_And_Latest_Export()
    {
        var e = new Env();
        var (doc, job) = await e.SeedAsync();
        var status = await e.Queries.GetDocumentExportStatusAsync(doc.Id);
        Assert.Equal("Completed", status.DocumentStatus);
        Assert.Equal("Pending", status.ExportStatus);
        Assert.Equal(job.Id, status.ExportId);

        var none = new DocumentContext { Id = Guid.NewGuid(), Status = DocumentStatus.Completed };
        await e.Documents.UpsertAsync(none);
        Assert.Equal(ExportQueryService.NotExported, (await e.Queries.GetDocumentExportStatusAsync(none.Id)).ExportStatus);
        await Assert.ThrowsAsync<DocumentNotFoundForExportException>(() => e.Queries.GetDocumentExportStatusAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Document_Export_Status_Never_Hides_A_Failed_Destination()
    {
        var e = new Env();
        var doc = new DocumentContext { Id = Guid.NewGuid(), Status = DocumentStatus.Completed };
        await e.Documents.UpsertAsync(doc);
        async Task<ExportJob> AddAsync(string destination, int minute, bool ok)
        {
            var at = T0.AddMinutes(minute);
            var job = ExportJob.CreatePending(doc.Id, "Invoice", "m", "1", destination, "c", "{}", "h", "u", at);
            job.Queue(at); job.StartExecution(at);
            if (ok) job.MarkExported(at); else job.MarkFailed(at, "refused");
            await e.Jobs.SaveAsync(job);
            return job;
        }

        // Nothing could be built at first; the later exports replace that error.
        await e.Jobs.SaveAsync(ExportJob.CreateFailedPermanent(doc.Id, "Invoice", null, null, null, "c", "ValidationFailed", "u", T0));
        Assert.Equal("FailedPermanent", (await e.Queries.GetDocumentExportStatusAsync(doc.Id)).ExportStatus);
        await AddAsync("a", 1, ok: true);
        Assert.Equal("Exported", (await e.Queries.GetDocumentExportStatusAsync(doc.Id)).ExportStatus);

        // One destination fails, a later one succeeds: the document still reports the failure.
        var failed = await AddAsync("b", 2, ok: false);
        await AddAsync("c", 3, ok: true);
        var status = await e.Queries.GetDocumentExportStatusAsync(doc.Id);
        Assert.Equal((failed.Status.ToString(), failed.Id), (status.ExportStatus, status.ExportId!.Value));

        Assert.Equal(["c", "b", "a", ""], (await e.Queries.ListAsync(1, 10, null, doc.Id)).Items.Select(i => i.DestinationId));
    }

    [Fact]
    public async Task Metrics_Count_Exports_Retries_Failures_Duration_And_Last_Times()
    {
        var e = new Env();
        var (_, a) = await e.SeedAsync();
        a.Queue(T0); a.StartExecution(T0); a.MarkExported(T0);
        var (_, b) = await e.SeedAsync();
        b.Queue(T0);
        for (var i = 0; i < 3; i++) { b.StartExecution(T0); if (b.MarkFailed(T0, "x") == ExportStatus.Failed) b.Queue(T0); }
        await e.SeedAsync();
        await e.AttemptAsync(a, 1, true, 100);
        await e.AttemptAsync(b, 1, false, 200);
        await e.AttemptAsync(b, 2, false, 300);
        await e.AttemptAsync(b, 3, false, 400);

        var m = (await e.Monitor.GetAsync()).Metrics;
        Assert.Equal(3, m.ExportCount);
        Assert.Equal(1, m.SuccessCount);
        Assert.Equal(1, m.FailureCount);
        Assert.Equal(2, m.RetryCount);
        Assert.Equal(0.5, m.SuccessRate);
        Assert.Equal(250, m.AverageDeliveryDurationMs);
        Assert.NotNull(m.LastSuccess);
        Assert.NotNull(m.LastFailure);
    }

    [Fact]
    public async Task Connector_Health_Is_Healthy_Warning_Or_Offline()
    {
        var e = new Env();
        Assert.Equal(ConnectorHealthStatus.Healthy, (await e.Monitor.GetAsync()).Health.Status);
        var (_, j) = await e.SeedAsync();
        await e.AttemptAsync(j, 1, true);
        Assert.Equal(ConnectorHealthStatus.Healthy, (await e.Monitor.GetAsync()).Health.Status);
        await e.AttemptAsync(j, 2, false);
        Assert.Equal(ConnectorHealthStatus.Warning, (await e.Monitor.GetAsync()).Health.Status);
        await e.AttemptAsync(j, 3, false);
        await e.AttemptAsync(j, 4, false);
        var health = (await e.Monitor.GetAsync()).Health;
        Assert.Equal(ConnectorHealthStatus.Offline, health.Status);
        Assert.Equal("RestApi", health.ConnectorType);
        await e.AttemptAsync(j, 5, true);
        Assert.Equal(ConnectorHealthStatus.Warning, (await e.Monitor.GetAsync()).Health.Status); // recovered, but recent failures remain in the window
    }
}
