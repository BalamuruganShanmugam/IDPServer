using BoldIdp.Application.Exports;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Connectors;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

public sealed class ExportExecutionTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class EmptySource : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    /// <summary>Connector double that answers from a script of status codes (null = timeout) and records every call.</summary>
    private sealed class ScriptedConnector(params int?[] script) : IDestinationConnector
    {
        public readonly List<ConnectorRequest> Requests = [];
        private int _i;
        public IReadOnlyList<string> ValidateConfiguration(ConnectorContext context) => [];
        public ConnectorRequest BuildRequest(ConnectorContext c) => new("POST", new Uri(c.EndpointUrl), new Dictionary<string, string> { ["Idempotency-Key"] = c.ExportJobId.ToString(), ["X-Correlation-Id"] = c.CorrelationId }, c.Payload, "application/json", c.ExportJobId, c.CorrelationId, TimeSpan.FromSeconds(1));
        public Task<ConnectorResponse> ExecuteAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var code = script[Math.Min(_i++, script.Length - 1)];
            return Task.FromResult(new ConnectorResponse(code, code is null ? "" : "body", code is null, TimeSpan.FromMilliseconds(5)));
        }

        public ConnectorResult ParseResponse(ConnectorResponse r) => new RestDestinationConnector(new HttpClient()).ParseResponse(r);
    }

    private sealed class Env
    {
        public Clock Clock = new();
        public InMemoryExportJobRepository Jobs = new();
        public InMemoryDeliveryRecordRepository Records = new();
        public InMemoryDeliveryAttemptRepository Attempts = new();
        public InMemoryExportEventRepository Events = new();
        public InMemoryExportExecutionLock Lock = new();
        public InMemorySchemaPackageRepository Packages = new(new EmptySource());
        public ScriptedConnector Connector;
        public ExportExecutor Executor;
        public ExportScheduler Scheduler;

        public Env(params int?[] script)
        {
            Connector = new ScriptedConnector(script);
            Executor = new ExportExecutor(Jobs, Records, Attempts, Events, Lock, new ExportMappingResolver(Packages), Connector, new InMemoryConnectorCredentialProvider(), NullLogger<ExportExecutor>.Instance, Clock);
            Scheduler = new ExportScheduler(Jobs, Events, Executor, Options.Create(new ExportSchedulerOptions()), NullLogger<ExportScheduler>.Instance, Clock);
        }

        public async Task<ExportJob> SeedAsync(bool pending = true)
        {
            await Packages.AddAsync(new SchemaPackage(
                new PackageMetadata(new PackageId("pkg"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
                "Invoice", "Invoice Processing", new SchemaDefinition("Invoice Processing", "Invoice", Array.Empty<FieldDefinition>()),
                new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(),
                [new MappingDefinition(MappingDestination.CustomApi, [new MappingEntryDefinition("Vendor", "vendor")], new ApiConfigurationDefinition("https://example.com/api"))],
                Array.Empty<TestDefinition>()));
            var job = ExportJob.CreatePending(Guid.NewGuid(), "Invoice Processing", "pkg:CustomApi", "1.0.0", "pkg:CustomApi", "corr-9", "{\"vendor\":\"ACME\"}", "HASH", "u", Clock.Now);
            await Jobs.SaveAsync(job);
            return job;
        }

        public async Task<string[]> EventTypesAsync(ExportJob j) => (await Events.GetByExportJobAsync(j.Id)).Select(e => e.EventType).ToArray();
    }

    [Fact]
    public void StateMachine_Allows_Only_Valid_Transitions()
    {
        var now = DateTimeOffset.UtcNow;
        ExportJob New() => ExportJob.CreatePending(Guid.NewGuid(), "s", "m", "1", "d", "c", "{}", "h", "u", now);

        var pending = New();
        Assert.Throws<ExportStateException>(() => pending.MarkExported(now));        // Pending -> Exported
        Assert.Throws<ExportStateException>(() => pending.StartExecution(now));      // Pending -> Exporting
        Assert.Throws<ExportStateException>(() => pending.ManualRetry(now));         // Pending -> Queued by manual retry

        var exported = New(); exported.Queue(now); exported.StartExecution(now); exported.MarkExported(now);
        Assert.Throws<ExportStateException>(() => exported.Queue(now));              // Exported -> Queued
        Assert.Throws<ExportStateException>(() => exported.MarkFailed(now, "x"));    // Exported -> Failed
        Assert.Throws<ExportStateException>(() => exported.ManualRetry(now));        // AC-IDEM-002

        var permanent = ExportJob.CreateFailedPermanent(Guid.NewGuid(), "s", null, null, null, "c", "MappingMissing", "u", now);
        Assert.Throws<ExportStateException>(() => permanent.Queue(now));             // FailedPermanent -> Queued only via manual retry
    }

    [Fact]
    public async Task Success_On_First_Attempt_Exports_Records_Attempt_And_Uses_Idempotency_Key()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        Assert.Equal(1, await e.Scheduler.RunOnceAsync());

        Assert.Equal(ExportStatus.Exported, job.Status);
        Assert.Equal(1, job.Attempts);
        var attempt = Assert.Single(await e.Attempts.GetByExportJobAsync(job.Id));
        Assert.Equal(1, attempt.AttemptNumber);
        Assert.Equal("Succeeded", attempt.Result);
        Assert.Equal("200", attempt.ResponseCode);
        Assert.Equal("{\"vendor\":\"ACME\"}", attempt.RequestPayload);
        Assert.Equal("corr-9", attempt.CorrelationId);
        var record = Assert.Single(await e.Records.GetByExportJobAsync(job.Id));
        Assert.Equal(DeliveryStatus.Succeeded, record.Status);
        Assert.Equal("corr-9", record.CorrelationId);
        Assert.Equal(job.Id.ToString(), e.Connector.Requests.Single().Headers["Idempotency-Key"]);
        Assert.Equal(["ExportQueued", "ExportStarted", "ExportSucceeded"], await e.EventTypesAsync(job));
    }

    [Fact]
    public async Task Failures_Retry_As_Attempt_1_2_3_Then_FailedPermanent_Never_A_Fourth()
    {
        var e = new Env(null, 500, 500, 200);
        var job = await e.SeedAsync();

        await e.Scheduler.RunOnceAsync();           // Attempt 1: timeout -> requeued
        Assert.Equal(ExportStatus.Queued, job.Status);
        Assert.Equal(1, job.Attempts);
        await e.Scheduler.RunOnceAsync();           // Attempt 2: 500 -> requeued
        Assert.Equal(ExportStatus.Queued, job.Status);
        await e.Scheduler.RunOnceAsync();           // Attempt 3: 500 -> FailedPermanent
        Assert.Equal(ExportStatus.FailedPermanent, job.Status);
        Assert.Equal(3, job.Attempts);

        Assert.Equal(0, await e.Scheduler.RunOnceAsync());   // AC-EXP-008: automatic retry rejected
        Assert.Equal(3, e.Connector.Requests.Count);

        var attempts = (await e.Attempts.GetByExportJobAsync(job.Id)).ToArray();
        Assert.Equal([1, 2, 3], attempts.Select(a => a.AttemptNumber));
        Assert.Equal(["Timeout", "500", "500"], attempts.Select(a => a.ResponseCode));
        Assert.All(attempts, a => Assert.Equal("Failed", a.Result));
        var records = await e.Records.GetByExportJobAsync(job.Id);
        Assert.Single(records, r => r.IsFinalFailure);
        Assert.Contains("ExportMarkedPermanentFailure", await e.EventTypesAsync(job));
    }

    [Fact]
    public async Task Success_After_Failures_Keeps_Full_History()
    {
        var e = new Env(null, 500, 200);
        var job = await e.SeedAsync();
        for (var i = 0; i < 3; i++) await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Exported, job.Status);
        Assert.Equal(["Failed", "Failed", "Succeeded"], (await e.Attempts.GetByExportJobAsync(job.Id)).Select(a => a.Result));
    }

    [Fact]
    public async Task Exported_Job_Is_Never_Executed_Again()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportExecutionOutcome.Skipped, await e.Executor.ExecuteAsync(job.Id));   // AC-IDEM-001
        await e.Scheduler.RunOnceAsync();
        Assert.Single(e.Connector.Requests);
    }

    [Fact]
    public async Task Locked_Job_Is_Not_Executed_Twice()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        job.Queue(e.Clock.Now);
        using var held = e.Lock.TryAcquire(job.Id);
        Assert.NotNull(held);
        Assert.Null(e.Lock.TryAcquire(job.Id));
        Assert.Equal(ExportExecutionOutcome.Skipped, await e.Executor.ExecuteAsync(job.Id));   // AC-SCH-002
        Assert.Empty(e.Connector.Requests);
    }

    [Fact]
    public async Task Concurrent_Executions_Deliver_Once()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        job.Queue(e.Clock.Now);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => e.Executor.ExecuteAsync(job.Id))));
        Assert.Equal(1, outcomes.Count(o => o == ExportExecutionOutcome.Succeeded));
        Assert.Single(e.Connector.Requests);
    }

    [Fact]
    public async Task Stuck_Exporting_Job_Is_Requeued_After_15_Minutes_Only()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        job.Queue(e.Clock.Now);
        job.StartExecution(e.Clock.Now);

        e.Clock.Now = e.Clock.Now.AddMinutes(14);
        Assert.Equal(0, await e.Scheduler.RecoverStuckAsync());
        Assert.Equal(ExportStatus.Exporting, job.Status);

        e.Clock.Now = e.Clock.Now.AddMinutes(2);
        Assert.Equal(1, await e.Scheduler.RecoverStuckAsync());                                  // AC-SCH-003
        Assert.Equal(ExportStatus.Queued, job.Status);
        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Exported, job.Status);
        Assert.Equal(2, job.Attempts);                                                           // the interrupted attempt still counts
    }

    [Fact]
    public async Task Stuck_Job_On_Last_Attempt_Becomes_FailedPermanent_Not_A_Fourth_Attempt()
    {
        var e = new Env(500, 500);
        var job = await e.SeedAsync();
        await e.Scheduler.RunOnceAsync();
        await e.Scheduler.RunOnceAsync();
        job.StartExecution(e.Clock.Now);                                                          // attempt 3 starts and the process dies
        e.Clock.Now = e.Clock.Now.AddMinutes(16);
        await e.Scheduler.RecoverStuckAsync();
        Assert.Equal(ExportStatus.FailedPermanent, job.Status);
        Assert.Equal(3, job.Attempts);
    }

    [Fact]
    public async Task Manual_Retry_Requeues_FailedPermanent_Creates_New_Attempt_And_Audits()
    {
        var e = new Env(500, 500, 500, 200);
        var job = await e.SeedAsync();
        for (var i = 0; i < 3; i++) await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.FailedPermanent, job.Status);

        var retry = new ManualRetryService(e.Jobs, e.Events, e.Clock);
        var result = await retry.RetryAsync(job.Id, "ops");
        Assert.Equal(ExportStatus.Queued, result.Status);                                        // AC-MAN-001
        Assert.Equal(4, result.Attempt);
        Assert.Equal(3, job.Attempts);                                                           // not reset

        await e.Scheduler.RunOnceAsync();
        Assert.Equal(ExportStatus.Exported, job.Status);
        var attempts = await e.Attempts.GetByExportJobAsync(job.Id);
        Assert.Equal([1, 2, 3, 4], attempts.Select(a => a.AttemptNumber));                       // AC-MAN-002
        var types = await e.EventTypesAsync(job);
        Assert.Contains("ExportManualRetryRequested", types);                                    // AC-MAN-003
        Assert.Contains("ExportManualRetryStarted", types);
    }

    [Fact]
    public async Task Manual_Retry_Rejects_Exported_Unknown_And_Pending()
    {
        var e = new Env(200);
        var job = await e.SeedAsync();
        var retry = new ManualRetryService(e.Jobs, e.Events, e.Clock);
        await Assert.ThrowsAsync<ExportStateException>(() => retry.RetryAsync(job.Id, "ops"));   // Pending
        await e.Scheduler.RunOnceAsync();
        await Assert.ThrowsAsync<ExportStateException>(() => retry.RetryAsync(job.Id, "ops"));   // Exported
        await Assert.ThrowsAsync<ExportNotFoundException>(() => retry.RetryAsync(Guid.NewGuid(), "ops"));
    }

    [Fact]
    public async Task Missing_Destination_Fails_Attempt_Without_Calling_Connector()
    {
        var e = new Env(200);
        var job = ExportJob.CreatePending(Guid.NewGuid(), "Unknown Schema", "m", "1", "d", "c", "{}", "h", "u", e.Clock.Now);
        await e.Jobs.SaveAsync(job);
        await e.Scheduler.RunOnceAsync();
        Assert.Empty(e.Connector.Requests);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(ExportStatus.Queued, job.Status);
        Assert.Equal("Failed", (await e.Attempts.GetByExportJobAsync(job.Id)).Single().Result);
    }

    [Fact]
    public void Attempt_Repository_Contract_Has_No_Update_Or_Delete()
    {
        var methods = typeof(BoldIdp.Application.Abstractions.Repositories.IDeliveryAttemptRepository).GetMethods().Select(m => m.Name);
        // Append and read only (GetAllAsync feeds monitoring); anything that rewrites history would show up here.
        Assert.Equal(["AddAsync", "GetAllAsync", "GetByExportJobAsync"], methods.OrderBy(n => n));
        Assert.DoesNotContain(methods, n => n.Contains("Update") || n.Contains("Delete") || n.Contains("Save") || n.Contains("Remove"));
    }

    [Fact]
    public void Scheduler_Defaults_Are_30_Seconds_And_15_Minutes()
    {
        var o = new ExportSchedulerOptions();
        Assert.Equal(30, o.PollIntervalSeconds);
        Assert.Equal(15, o.StuckAfterMinutes);
        Assert.Equal(3, ExportJob.MaximumAttempts);
    }
}
