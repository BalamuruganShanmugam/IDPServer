using BoldIdp.Application.Health;
using BoldIdp.Application.Processing;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Phase 4 reliability: IDP-EX-004 (latest extraction), IDP-BG-001 (worker health), IDP-CF-001 (Syncfusion startup validation).</summary>
public sealed class Phase4ReliabilityTests
{
    // ---------- IDP-EX-004: latest extraction ----------

    private static DocumentExtraction Extraction(Guid documentId, DateTimeOffset at, Guid? id = null, string value = "v") => new(
        documentId, "Invoice", "engine", "1", 90m, at, [new DocumentExtractionField { FieldName = "A", FieldValue = value }])
    { Id = id ?? Guid.NewGuid() };

    private static async Task<InMemoryDocumentExtractionRepository> RepositoryWith(params DocumentExtraction[] extractions)
    {
        var repository = new InMemoryDocumentExtractionRepository(new InMemoryDocumentRepository());
        foreach (var extraction in extractions)
        {
            await repository.CreateExtractionAsync(extraction);
        }

        return repository;
    }

    [Fact]
    public async Task The_Latest_Extraction_Is_Returned_Whatever_Order_They_Were_Added_In()
    {
        var document = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        var oldest = Extraction(document, t, value: "old");
        var middle = Extraction(document, t.AddMinutes(5), value: "mid");
        var newest = Extraction(document, t.AddMinutes(10), value: "new");

        foreach (var order in new[] { new[] { oldest, middle, newest }, [newest, middle, oldest], [middle, newest, oldest] })
        {
            var repository = await RepositoryWith(order.Select(e => Extraction(document, e.ExtractedAtUtc, e.Id, e.Fields[0].FieldValue)).ToArray());
            Assert.Equal(newest.Id, (await repository.GetByDocumentIdAsync(document))!.Id);
        }
    }

    [Fact]
    public async Task The_Answer_Is_Stable_Across_Repeated_Calls()
    {
        var document = Guid.NewGuid();
        var t = DateTimeOffset.UtcNow;
        var repository = await RepositoryWith(Enumerable.Range(0, 25).Select(i => Extraction(document, t.AddSeconds(i))).ToArray());

        var first = (await repository.GetByDocumentIdAsync(document))!.Id;

        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(first, (await repository.GetByDocumentIdAsync(document))!.Id);
        }
    }

    [Fact]
    public async Task Equal_Timestamps_Break_The_Tie_By_Id_So_The_Choice_Is_Still_Deterministic()
    {
        var document = Guid.NewGuid();
        var t = DateTimeOffset.UtcNow;
        var low = Extraction(document, t, new Guid("00000000-0000-0000-0000-000000000001"));
        var high = Extraction(document, t, new Guid("00000000-0000-0000-0000-000000000002"));

        Assert.Equal(high.Id, (await (await RepositoryWith(low, high)).GetByDocumentIdAsync(document))!.Id);
        Assert.Equal(high.Id, (await (await RepositoryWith(high, low)).GetByDocumentIdAsync(document))!.Id);
    }

    [Fact]
    public async Task Other_Documents_And_Unknown_Documents_Are_Not_Mixed_In()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var t = DateTimeOffset.UtcNow;
        var repository = await RepositoryWith(Extraction(a, t), Extraction(b, t.AddHours(1)));

        Assert.Equal(a, (await repository.GetByDocumentIdAsync(a))!.DocumentId);
        Assert.Null(await repository.GetByDocumentIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Highlights_Come_From_The_Latest_Extraction()
    {
        var document = Guid.NewGuid();
        var t = DateTimeOffset.UtcNow;
        var latest = Extraction(document, t.AddMinutes(1));
        var repository = await RepositoryWith(Extraction(document, t), latest);

        var highlights = await repository.GetHighlightsAsync(document);

        Assert.Equal(latest.Fields[0].Id, Assert.Single(highlights).FieldId);
    }

    // ---------- IDP-BG-001: worker health ----------

    [Fact]
    public async Task Health_Is_Healthy_Before_The_Worker_Starts_And_While_It_Runs()
    {
        var state = new ProcessingWorkerState();
        var check = new ProcessingWorkerHealthCheck(state);

        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext())).Status);

        state.MarkStarted();
        state.RecordJobHandled();
        var running = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, running.Status);
        Assert.Equal(1, running.Data["jobsHandled"]);
    }

    [Fact]
    public async Task Health_Is_Unhealthy_When_The_Worker_Started_And_Then_Stopped()
    {
        var state = new ProcessingWorkerState();
        state.MarkStarted();
        state.MarkStopped();

        var result = await new ProcessingWorkerHealthCheck(state).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("stopped", result.Description);
    }

    [Fact]
    public async Task Health_Is_Degraded_After_Repeated_Failures_And_Recovers_After_A_Success()
    {
        var state = new ProcessingWorkerState();
        state.MarkStarted();
        var check = new ProcessingWorkerHealthCheck(state);

        for (var i = 0; i < ProcessingWorkerState.DegradedAfterConsecutiveFailures - 1; i++)
        {
            state.RecordUnexpectedFailure(new InvalidOperationException("boom"));
        }

        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext())).Status);

        state.RecordUnexpectedFailure(new InvalidOperationException("boom"));
        var degraded = await check.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Degraded, degraded.Status);
        Assert.Contains("boom", (string)degraded.Data["lastFailure"]);

        state.RecordJobHandled();
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext())).Status);
    }

    // ---------- IDP-CF-001: Syncfusion startup validation ----------

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public readonly List<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public void A_Missing_Key_Is_Reported_As_NotConfigured_With_Syncfusions_Own_Message()
    {
        var logger = new CapturingLogger();

        var status = SyncfusionLicenseBootstrapper.Evaluate(null, [], logger);

        // Syncfusion keeps the registered key for the whole process, so its wording ("trial" or "invalid") depends on what other tests registered.
        // The state does not: it comes from the configured key being blank.
        Assert.Equal(SyncfusionLicenseState.NotConfigured, status.State);
        Assert.False(status.IsHealthy);
        Assert.False(string.IsNullOrWhiteSpace(status.Message));
    }

    [Fact]
    public void A_Blank_Key_Is_The_Same_As_No_Key()
    {
        Assert.Equal(SyncfusionLicenseState.NotConfigured, SyncfusionLicenseBootstrapper.Evaluate("   ", [], new CapturingLogger()).State);
    }

    [Fact]
    public void A_Garbage_Key_Is_Reported_Invalid_Not_Silently_Accepted()
    {
        var status = SyncfusionLicenseBootstrapper.Evaluate("this-is-not-a-license-key", [], new CapturingLogger());

        Assert.Equal(SyncfusionLicenseState.Invalid, status.State);
        Assert.Contains("invalid", status.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(status.IsHealthy);
    }

    [Fact]
    public void Missing_Native_Libraries_Are_Listed_And_Make_The_Status_Unhealthy()
    {
        var status = SyncfusionLicenseBootstrapper.Evaluate(null, ["libThisLibraryDoesNotExist"], new CapturingLogger());

        Assert.Equal(["libThisLibraryDoesNotExist"], status.MissingDependencies);
        Assert.False(status.IsHealthy);
    }

    [Fact]
    public void Register_Logs_A_Warning_Without_A_Key_And_One_Per_Missing_Dependency()
    {
        var logger = new CapturingLogger();

        SyncfusionLicenseBootstrapper.Register(null, logger, ["libThisLibraryDoesNotExist"]);

        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning && e.Text.Contains("libThisLibraryDoesNotExist"));
        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning && e.Text.Contains("NotConfigured"));
    }

    [Fact]
    public void Register_Logs_An_Error_For_An_Invalid_Key()
    {
        var logger = new CapturingLogger();

        SyncfusionLicenseBootstrapper.Register("this-is-not-a-license-key", logger, []);

        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Text.Contains("Invalid"));
    }

    [Fact]
    public async Task Readiness_Is_Degraded_For_A_Missing_Or_Bad_License_And_Reports_The_State()
    {
        SyncfusionLicenseBootstrapper.Register("this-is-not-a-license-key", new CapturingLogger(), ["libThisLibraryDoesNotExist"]);

        var result = await new SyncfusionConfigurationHealthCheck().CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("Invalid", result.Data["licenseState"]);
        Assert.Equal("libThisLibraryDoesNotExist", result.Data["missingDependencies"]);
    }

    [Fact]
    public void The_Old_Silent_Swallow_Is_Gone()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "BoldIdp.Application", "Health", "SyncfusionLicenseBootstrapper.cs"));

        Assert.DoesNotMatch(@"catch\s*\r?\n\s*\{", source);
        Assert.DoesNotContain("Best effort only", source);
    }
}
