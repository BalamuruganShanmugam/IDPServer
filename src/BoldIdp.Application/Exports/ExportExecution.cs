using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Exports;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Exports;

/// <summary>Scheduler settings (S-009A §31). Defaults: poll every 30 seconds, recover Exporting jobs after 15 minutes.</summary>
public sealed class ExportSchedulerOptions
{
    public const string SectionName = "ExportScheduler";

    public bool Enabled { get; set; } = true;
    public double PollIntervalSeconds { get; set; } = 30;
    public double StuckAfterMinutes { get; set; } = 15;
}

/// <summary>Result of one execution request.</summary>
public enum ExportExecutionOutcome
{
    Skipped = 0,
    Succeeded = 1,
    Retrying = 2,
    FailedPermanent = 3
}

/// <summary>
/// Executes one queued ExportJob: lock, Queued to Exporting, deliver the stored payload snapshot through the connector, record the
/// DeliveryRecord and an immutable DeliveryAttempt, then Exported, or Failed and requeued, or FailedPermanent after the third attempt
/// (S-009A §8B, §9, §21, §25). The document is never touched (§22).
/// </summary>
public sealed class ExportExecutor
{
    private readonly IExportJobRepository _jobs;
    private readonly IDeliveryRecordRepository _records;
    private readonly IDeliveryAttemptRepository _attempts;
    private readonly IExportEventRepository _events;
    private readonly IExportExecutionLock _lock;
    private readonly IExportMappingResolver _resolver;
    private readonly IDestinationConnector _connector;
    private readonly IConnectorCredentialProvider _credentials;
    private readonly TimeProvider _time;
    private readonly ILogger<ExportExecutor> _logger;
    private readonly BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? _destinations;
    private readonly BoldIdp.Application.Integrations.DestinationOperationsService? _operations;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    internal static readonly Guid DefaultTenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public ExportExecutor(IExportJobRepository jobs, IDeliveryRecordRepository records, IDeliveryAttemptRepository attempts, IExportEventRepository events, IExportExecutionLock executionLock, IExportMappingResolver resolver, IDestinationConnector connector, IConnectorCredentialProvider credentials, ILogger<ExportExecutor> logger, TimeProvider? time = null, BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? destinations = null, BoldIdp.Application.Integrations.DestinationOperationsService? operations = null, BoldIdp.Domain.IDocumentRepository? documents = null)
    {
        _destinations = destinations;
        _operations = operations;
        _documents = documents;
        _jobs = jobs;
        _records = records;
        _attempts = attempts;
        _events = events;
        _lock = executionLock;
        _resolver = resolver;
        _connector = connector;
        _credentials = credentials;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<ExportExecutionOutcome> ExecuteAsync(Guid exportJobId, CancellationToken cancellationToken = default)
    {
        using var held = _lock.TryAcquire(exportJobId);
        if (held is null)
        {
            _logger.LogInformation("ExportJob {JobId} is already executing; skipped.", exportJobId);
            return ExportExecutionOutcome.Skipped;
        }

        var job = await _jobs.GetAsync(exportJobId, cancellationToken);
        if (job is null || job.Status != ExportStatus.Queued)
        {
            // Exported, FailedPermanent and in-flight jobs are never executed again automatically (AC-IDEM-001, AC-EXP-008).
            return ExportExecutionOutcome.Skipped;
        }

        // Deleted by another server, or while this export was being created: its data is never sent.
        if (_documents is not null && await _documents.GetByIdAsync(job.DocumentId, cancellationToken) is null)
        {
            await Processing.DocumentDeleteService.StopAsync(_jobs, _events, job, _time.GetUtcNow(), cancellationToken);
            return ExportExecutionOutcome.FailedPermanent;
        }

        // A paused destination receives nothing: the export waits, without using an attempt, until the destination is resumed.
        if (await DestinationPausedAsync(_destinations, job, cancellationToken))
        {
            return ExportExecutionOutcome.Skipped;
        }

        if (await DestinationRemovalService.IsDeletedAsync(_destinations, job.DestinationId, cancellationToken))
        {
            await DestinationRemovalService.StopAsync(_jobs, _events, job, _time.GetUtcNow(), cancellationToken);
            return ExportExecutionOutcome.FailedPermanent;
        }

        var manual = job.ManualRetryPending;
        var started = _time.GetUtcNow();
        var attemptNumber = job.StartExecution(started);
        await _jobs.SaveAsync(job, cancellationToken);
        await RecordAsync(job, manual ? ExportEventTypes.ManualRetryStarted : ExportEventTypes.Started, started, $"Attempt {attemptNumber}", cancellationToken);

        var record = new DeliveryRecord(job.Id, job.DestinationId, attemptNumber, job.CorrelationId, started);
        await _records.SaveAsync(record, cancellationToken);

        var (result, requestPayload, failure) = await DeliverAsync(job, cancellationToken);
        var completed = _time.GetUtcNow();
        var success = result?.Success == true;
        var failureCode = success ? null : result?.FailureCode ?? failure?.Code ?? ConnectorFailureCodes.ConnectorFailure;
        var failureMessage = success ? null : result?.FailureReason ?? failure?.Message ?? "Delivery failed.";
        var responseCode = result?.ResponseCode?.ToString() ?? (failureCode == ConnectorFailureCodes.Timeout ? "Timeout" : "None");

        await _attempts.AddAsync(new DeliveryAttempt(Guid.NewGuid(), job.Id, record.Id, attemptNumber, job.CorrelationId, started, completed, completed - started,
            requestPayload, result?.ResponsePayload ?? string.Empty, responseCode, success ? "Succeeded" : "Failed", failureMessage), cancellationToken);

        if (success)
        {
            record.Succeed(completed);
            job.MarkExported(completed);
            await _records.SaveAsync(record, cancellationToken);
            await _jobs.SaveAsync(job, cancellationToken);
            await RecordAsync(job, ExportEventTypes.Succeeded, completed, null, cancellationToken);
            return ExportExecutionOutcome.Succeeded;
        }

        var status = job.MarkFailed(completed, failureCode!);
        var final = status == ExportStatus.FailedPermanent;
        record.Fail(completed, failureCode!, failureMessage!, final);
        await _records.SaveAsync(record, cancellationToken);
        await RecordAsync(job, ExportEventTypes.Failed, completed, $"{failureCode}: {failureMessage}", cancellationToken);
        if (final)
        {
            await _jobs.SaveAsync(job, cancellationToken);
            await RecordAsync(job, ExportEventTypes.MarkedPermanentFailure, completed, null, cancellationToken);
            return ExportExecutionOutcome.FailedPermanent;
        }

        job.Queue(completed);
        await _jobs.SaveAsync(job, cancellationToken);
        await RecordAsync(job, ExportEventTypes.Queued, completed, "Automatic retry", cancellationToken);
        return ExportExecutionOutcome.Retrying;
    }

    /// <summary>The export's saved destination exists and is paused.</summary>
    internal static async Task<bool> DestinationPausedAsync(BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? destinations, ExportJob job, CancellationToken cancellationToken)
    {
        if (destinations is null || !Guid.TryParse(job.DestinationId, out var id)) return false;
        var saved = await destinations.GetByIdAsync(id, DefaultTenantId, cancellationToken);
        return saved is { IsEnabled: false };
    }

    private async Task<(ConnectorResult? Result, string RequestPayload, (string Code, string Message)? Failure)> DeliverAsync(ExportJob job, CancellationToken cancellationToken)
    {
        // A job whose destination is a saved REST, Database or SFTP destination goes through its dispatcher.
        if (_destinations is not null && _operations is not null && Guid.TryParse(job.DestinationId, out var destinationGuid))
        {
            var saved = await _destinations.GetByIdAsync(destinationGuid, DefaultTenantId, cancellationToken);
            if (saved is not null)
            {
                try
                {
                    var mapping = job.MappingSnapshot;
                    // While columns are renamed the export waits. Afterwards it reads the names again, so it never adds an old column back.
                    await using var tables = saved.DestinationType == BoldIdp.Domain.Integrations.IntegrationDestinationType.SqlDatabase
                        ? await _operations.HoldTablesAsync(DefaultTenantId, saved.ConfigurationJson, alone: false, cancellationToken) : null;
                    if (tables?.Problem is { } problem)
                        return (new ConnectorResult(false, null, ConnectorFailureCodes.ConnectorFailure, problem, true, string.Empty, TimeSpan.Zero), job.PayloadSnapshot, null);
                    if (tables is not null)
                    {
                        saved = await _destinations.GetByIdAsync(destinationGuid, DefaultTenantId, cancellationToken);
                        if (saved is null) return (null, job.PayloadSnapshot, (ExportMappingIssueCodes.DestinationMissing, ExportJob.DestinationDeleted));
                        mapping = (await _jobs.GetAsync(job.Id, cancellationToken))?.MappingSnapshot ?? mapping;
                    }

                    var delivered = await _operations.DeliverAsync(DefaultTenantId, saved.DestinationType, saved.ConfigurationJson, job.PayloadSnapshot, job.Id, job.DocumentId, cancellationToken, job.SchemaId, mapping);
                    if (saved.DestinationType == BoldIdp.Domain.Integrations.IntegrationDestinationType.SFTP && delivered is { HostKey: { } hostKey, HostKeyProblem: null })
                        await RecordHostKeyAsync(_destinations, destinationGuid, DefaultTenantId, hostKey, _logger, cancellationToken);
                    var duration = TimeSpan.Zero;
                    return delivered.Success
                        ? (ConnectorResult.Ok(200, delivered.Message, duration), job.PayloadSnapshot, null)
                        : (new ConnectorResult(false, null, ConnectorFailureCodes.ConnectorFailure, delivered.Message, true, string.Empty, duration), job.PayloadSnapshot, null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Saved destination delivery threw for ExportJob {JobId} CorrelationId={CorrelationId}", job.Id, job.CorrelationId);
                    return (null, job.PayloadSnapshot, (ConnectorFailureCodes.ConnectorFailure, ex.GetType().Name));
                }
            }

            // Deleted after the check above: never the schema's own address instead.
            return (null, job.PayloadSnapshot, (ExportMappingIssueCodes.DestinationMissing, ExportJob.DestinationDeleted));
        }

        // The payload comes from the stored snapshot (AC-PAY-002); only the destination endpoint is read from the schema package.
        var resolution = await _resolver.ResolveAsync(job.SchemaId, cancellationToken);
        var api = resolution.Mapping?.ApiConfiguration;
        if (api is null || !resolution.IsValid && resolution.Mapping is null)
        {
            return (null, job.PayloadSnapshot, (ExportMappingIssueCodes.DestinationMissing, "Destination configuration not found."));
        }

        var credentials = await _credentials.GetAsync(job.DestinationId, cancellationToken);
        var context = new ConnectorContext(job.Id, job.CorrelationId, api.EndpointUrl, api.HttpMethod.ToString(), job.PayloadSnapshot, null, credentials);
        var errors = _connector.ValidateConfiguration(context);
        if (errors.Count > 0)
        {
            return (null, job.PayloadSnapshot, (ExportMappingIssueCodes.ConfigurationInvalid, string.Join(" ", errors)));
        }

        try
        {
            var request = _connector.BuildRequest(context);
            var response = await _connector.ExecuteAsync(request, cancellationToken);
            return (_connector.ParseResponse(response), request.Body, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Connector threw for ExportJob {JobId} CorrelationId={CorrelationId}", job.Id, job.CorrelationId);
            return (null, job.PayloadSnapshot, (ConnectorFailureCodes.ConnectorFailure, ex.GetType().Name));
        }
    }

    /// <summary>
    /// Saves the key of a saved SFTP destination that has none. Never replaces a key, and never fails the caller: the connection was
    /// made, and the next one records the key.
    /// </summary>
    public static async Task RecordHostKeyAsync(BoldIdp.Domain.Integrations.IIntegrationDestinationRepository destinations, Guid id, Guid tenantId, string hostKey, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var current = (await destinations.GetByIdAsync(id, tenantId, cancellationToken))?.ConfigurationJson;
                if (current is null || SftpHostKeys.HasKey(current)) return;
                if (!await destinations.TryReplaceConfigurationAsync(id, tenantId, current, SftpHostKeys.Record(current, hostKey), cancellationToken)) continue; // changed meanwhile: read it again
                logger.LogInformation("Audit: host key {HostKey} recorded automatically for SFTP destination {DestinationId}", hostKey, id);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The host key of SFTP destination {DestinationId} could not be recorded.", id);
        }
    }

    private Task RecordAsync(ExportJob job, string type, DateTimeOffset at, string? detail, CancellationToken cancellationToken) =>
        _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, type, job.CorrelationId, at, detail), cancellationToken);
}

/// <summary>One scheduler pass (S-009A §31): recover stuck jobs, queue Pending jobs, execute Queued jobs.</summary>
public sealed class ExportScheduler
{
    private readonly IExportJobRepository _jobs;
    private readonly IExportEventRepository _events;
    private readonly ExportExecutor _executor;
    private readonly ExportSchedulerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ExportScheduler> _logger;

    private readonly BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? _destinations;

    public ExportScheduler(IExportJobRepository jobs, IExportEventRepository events, ExportExecutor executor, Microsoft.Extensions.Options.IOptions<ExportSchedulerOptions> options, ILogger<ExportScheduler> logger, TimeProvider? time = null,
        BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? destinations = null)
    {
        _destinations = destinations;
        _jobs = jobs;
        _events = events;
        _executor = executor;
        _options = options.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await RecoverStuckAsync(cancellationToken);

        var now = _time.GetUtcNow();
        foreach (var job in await _jobs.GetByStatusAsync(ExportStatus.Pending, cancellationToken))
        {
            // An export for a paused destination stays Pending until the destination is resumed.
            if (await ExportExecutor.DestinationPausedAsync(_destinations, job, cancellationToken)) continue;
            job.Queue(now);
            await _jobs.SaveAsync(job, cancellationToken);
            await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.Queued, job.CorrelationId, now), cancellationToken);
        }

        var executed = 0;
        foreach (var job in await _jobs.GetByStatusAsync(ExportStatus.Queued, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _executor.ExecuteAsync(job.Id, cancellationToken) != ExportExecutionOutcome.Skipped) executed++;
        }

        return executed;
    }

    /// <summary>Resets jobs in Exporting for longer than the stuck threshold (AC-SCH-003).</summary>
    public async Task<int> RecoverStuckAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var threshold = TimeSpan.FromMinutes(_options.StuckAfterMinutes);
        var recovered = 0;
        foreach (var job in await _jobs.GetByStatusAsync(ExportStatus.Exporting, cancellationToken))
        {
            if (now - job.UpdatedOn <= threshold) continue;
            var status = job.RecoverStuck(now);
            await _jobs.SaveAsync(job, cancellationToken);
            var type = status == ExportStatus.Queued ? ExportEventTypes.Queued : ExportEventTypes.MarkedPermanentFailure;
            await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, type, job.CorrelationId, now, "Recovered from a stuck Exporting state"), cancellationToken);
            _logger.LogWarning("ExportJob {JobId} was stuck in Exporting; now {Status}.", job.Id, status);
            recovered++;
        }

        return recovered;
    }
}

/// <summary>Outcome of a manual retry request.</summary>
public sealed record ManualRetryResult(ExportStatus Status, int Attempt);

public sealed class ExportNotFoundException(Guid id) : Exception($"Export {id} was not found.");

/// <summary>Manual retry (S-009A §30): FailedPermanent to Queued only, never resets the job, appends audit events.</summary>
public sealed class ManualRetryService
{
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    private readonly IExportJobRepository _jobs;
    private readonly IExportEventRepository _events;
    private readonly TimeProvider _time;

    private readonly CreateExportJobHandler? _rebuild;
    private readonly BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? _destinations;

    public ManualRetryService(IExportJobRepository jobs, IExportEventRepository events, TimeProvider? time = null, CreateExportJobHandler? rebuild = null,
        BoldIdp.Domain.Integrations.IIntegrationDestinationRepository? destinations = null, BoldIdp.Domain.IDocumentRepository? documents = null)
    {
        _documents = documents;
        _destinations = destinations;
        _rebuild = rebuild;
        _jobs = jobs;
        _events = events;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Exports an approved document to the saved destinations that do not have it yet.</summary>
    /// <exception cref="ExportStateException">The document is not approved, there is nothing new to export, or the export failed.</exception>
    public async Task<ExportJob> ExportDocumentAsync(Guid documentId, string? requestedBy, CancellationToken cancellationToken = default)
    {
        var document = _documents is null ? null : await _documents.GetByIdAsync(documentId, cancellationToken);
        if (document?.Status != BoldIdp.Domain.DocumentStatus.Completed || _rebuild is null)
        {
            throw new ExportStateException("Only an approved document can be exported.");
        }

        var created = await _rebuild.ExportApprovedAsync(documentId, null, requestedBy, cancellationToken)
            ?? throw new ExportStateException("There is nothing new to export. Every saved destination already has this document, or no destination is saved.");
        return created.Status == ExportStatus.FailedPermanent
            ? throw new ExportStateException($"The export failed: {created.FailureReason}.")
            : created;
    }

    /// <exception cref="ExportNotFoundException">The export does not exist.</exception>
    /// <exception cref="ExportStateException">The export is not FailedPermanent (Exported jobs are rejected, AC-IDEM-002) or cannot be retried.</exception>
    public async Task<ManualRetryResult> RetryAsync(Guid exportJobId, string? requestedBy, CancellationToken cancellationToken = default)
    {
        var job = await _jobs.GetAsync(exportJobId, cancellationToken) ?? throw new ExportNotFoundException(exportJobId);
        var now = _time.GetUtcNow();

        if (_documents is not null && await _documents.GetByIdAsync(job.DocumentId, cancellationToken) is null)
        {
            throw new ExportStateException("The document was deleted, so this export cannot be retried.");
        }

        // An export that failed before its payload was built (no destination was available) cannot be sent again as it is: it is
        // built again from the approved review for the destinations saved now. The document's export status follows the new export.
        if (job.Status == ExportStatus.FailedPermanent && string.IsNullOrEmpty(job.PayloadSnapshot) && _rebuild is not null)
        {
            var rebuilt = await _rebuild.RebuildAsync(job, requestedBy, cancellationToken)
                ?? throw new ExportStateException("There is nothing new to export. Every saved destination already has this document, or no destination is saved.");
            if (rebuilt.Status == ExportStatus.FailedPermanent)
            {
                await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.ManualRetryRequested, job.CorrelationId, now, $"Failed again as export {rebuilt.Id}: {rebuilt.FailureReason}"), cancellationToken);
                throw new ExportStateException($"The export failed again: {rebuilt.FailureReason}.");
            }

            await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.ManualRetryRequested, job.CorrelationId, now, $"Rebuilt as export {rebuilt.Id}"), cancellationToken);
            return new ManualRetryResult(rebuilt.Status, 1);
        }

        if (await DestinationRemovalService.IsDeletedAsync(_destinations, job.DestinationId, cancellationToken))
        {
            throw new ExportStateException("The destination was deleted, so this export cannot be retried.");
        }

        job.ManualRetry(now);
        await _jobs.SaveAsync(job, cancellationToken);
        await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.ManualRetryRequested, job.CorrelationId, now, requestedBy), cancellationToken);
        await _events.AddAsync(new ExportEvent(Guid.NewGuid(), job.Id, ExportEventTypes.Queued, job.CorrelationId, now, "Manual retry"), cancellationToken);
        return new ManualRetryResult(job.Status, job.Attempts + 1);
    }
}
