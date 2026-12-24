using BoldIdp.Application.Abstractions;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.SftpIntake;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.SftpIntake;

/// <summary>Runs one poll cycle for one SFTP source (S-009F §1.1): connect, discover, import stable files, apply the after-import action.</summary>
public sealed class SftpIntakeProcessor
{
    /// <summary>Shown as the "Subject" of SFTP rows in the shared Source activity log.</summary>
    public const string ActivitySubject = "SFTP";

    private readonly ISftpSourceRepository _sources;
    private readonly ISftpLedger _ledger;
    private readonly IEmailActivityRepository _activity;
    private readonly ISftpConnector _connector;
    private readonly ISftpSecretProtector _protector;
    private readonly ISecretResolver _secretResolver;
    private readonly ISftpDocumentIngestor _ingestor;
    private readonly SftpIntakeOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<SftpIntakeProcessor> _logger;

    public SftpIntakeProcessor(
        ISftpSourceRepository sources,
        ISftpLedger ledger,
        IEmailActivityRepository activity,
        ISftpConnector connector,
        ISftpSecretProtector protector,
        ISecretResolver secretResolver,
        ISftpDocumentIngestor ingestor,
        IOptions<SftpIntakeOptions> options,
        TimeProvider clock,
        ILogger<SftpIntakeProcessor> logger)
    {
        _sources = sources;
        _ledger = ledger;
        _activity = activity;
        _connector = connector;
        _protector = protector;
        _secretResolver = secretResolver;
        _ingestor = ingestor;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    private TimeSpan Stability => TimeSpan.FromSeconds(Math.Max(0, _options.StabilitySeconds));

    private long MaxBytes => Math.Max(1, _options.MaxFileSizeMb) * 1024L * 1024L;

    /// <summary>Runs one cycle. Server problems are recorded on the source (Warning / Error) instead of thrown.</summary>
    public async Task RunAsync(SftpSource source, CancellationToken cancellationToken = default)
    {
        var s = source.Settings;
        var plain = SftpSourceService.Unprotect(_protector, source.Secrets);
        var resolvedPassword = await SftpSourceService.ResolvePasswordAsync(_secretResolver, source.TenantId, plain.Password, cancellationToken);
        if (resolvedPassword != plain.Password)
        {
            plain = plain with { Password = resolvedPassword };
        }
        var request = SftpSourceService.ConnectionFor(s, plain,
            TimeSpan.FromSeconds(Math.Max(1, _options.ConnectTimeoutSeconds)), TimeSpan.FromSeconds(Math.Max(1, _options.OperationTimeoutSeconds)));

        ISftpSession session;
        try
        {
            session = await _connector.ConnectAsync(request, cancellationToken);
        }
        catch (SftpConnectorException ex)
        {
            await FailSourceAsync(source, ex.Message, ex.Code, cancellationToken);
            return;
        }

        using (session)
        {
            Dictionary<string, SftpLedgerEntry>? ledger = null;
            try
            {
                if (!session.DirectoryExists(s.SourceFolder))
                {
                    await FailSourceAsync(source, "Source folder does not exist.", SftpErrorCode.NotFound, cancellationToken);
                    return;
                }

                ledger = (await _ledger.LoadAsync(source.Id, cancellationToken)).ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
                var waitingToSettle = await RunCycleAsync(session, source, ledger, cancellationToken);

                var now = _clock.GetUtcNow();
                var next = waitingToSettle && Stability < TimeSpan.FromMinutes(s.PollIntervalMinutes) ? now + Stability : now.AddMinutes(s.PollIntervalMinutes);
                var warning = PostActionWarning(s, ledger.Values, now);
                await SaveOutcomeAsync(source, latest => latest.RecordSuccess(now, next, warning), isFailure: false, cancellationToken);
            }
            catch (SftpConnectorException ex)
            {
                await FailSourceAsync(source, ex.Message, ex.Code, cancellationToken);
            }
            finally
            {
                if (ledger is not null)
                {
                    await _ledger.ReplaceAsync(source.Id, ledger.Values.ToArray(), CancellationToken.None);
                }
            }
        }
    }

    /// <summary>Returns true when some files were seen for the first time or changed, so the next look comes after the stability window.</summary>
    private async Task<bool> RunCycleAsync(ISftpSession session, SftpSource source, Dictionary<string, SftpLedgerEntry> ledger, CancellationToken cancellationToken)
    {
        var s = source.Settings;
        var listed = session.ListFiles(s.SourceFolder, s.IncludeSubfolders, SftpIntakeRules.MaxSubfolderDepth, SftpSourceService.ExcludedFolders(s))
            .Where(f => !SftpIntakeRules.IsTemporary(f.Name))
            .ToArray();
        var present = listed.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
        var waitingToSettle = false;

        var candidates = listed
            .Where(f => f.Length > 0 && SftpIntakeRules.TypeOf(f.Name) is not null)
            .OrderBy(f => f.LastWriteUtc)
            .Take(Math.Max(1, _options.MaxFilesPerCycle));

        foreach (var file in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var modified = file.LastWriteUtc.ToUnixTimeSeconds();
            ledger.TryGetValue(file.RelativePath, out var entry);

            if (entry is null || !entry.SameVersion(file.Length, modified))
            {
                // First look (or the sender replaced the file): remember it and import once it stops changing.
                ledger[file.RelativePath] = new SftpLedgerEntry(source.Id, file.RelativePath, file.Length, modified, SftpLedgerStatus.Seen, now, 0, null, null, null, now);
                waitingToSettle = true;
                continue;
            }

            switch (entry.Status)
            {
                case SftpLedgerStatus.Seen when now - entry.FirstSeenOn < Stability:
                    waitingToSettle = true;
                    break;
                case SftpLedgerStatus.Seen:
                    ledger[file.RelativePath] = await ImportAsync(session, source, file, entry, cancellationToken);
                    break;
                case SftpLedgerStatus.PostActionPending:
                    ledger[file.RelativePath] = await PostActionAsync(session, source, file, entry, retry: true, cancellationToken);
                    break;
                default:
                    break; // Imported or Failed with the same size and time: never imported twice
            }
        }

        Prune(ledger, present, _clock.GetUtcNow());
        return waitingToSettle;
    }

    private async Task<SftpLedgerEntry> ImportAsync(ISftpSession session, SftpSource source, SftpRemoteFile file, SftpLedgerEntry entry, CancellationToken cancellationToken)
    {
        var type = SftpIntakeRules.TypeOf(file.Name)!;
        if (file.Length > MaxBytes)
        {
            return await FailFileAsync(session, source, file, entry, $"File exceeds maximum size of {_options.MaxFileSizeMb} MB.", cancellationToken);
        }

        byte[] content;
        try
        {
            content = session.Download(file.FullPath, MaxBytes);
        }
        catch (SftpConnectorException ex) when (ex.Code == SftpErrorCode.NotFound)
        {
            return entry; // removed between listing and download; dropped from the ledger at the next look
        }
        catch (SftpConnectorException ex) when (ex.IsTransient)
        {
            return await RetryLaterAsync(session, source, file, entry, ex.Message, cancellationToken);
        }
        catch (SftpConnectorException ex)
        {
            return await FailFileAsync(session, source, file, entry, ex.Code == SftpErrorCode.PermissionDenied ? "Permission denied." : ex.Message, cancellationToken);
        }

        if (content.LongLength != file.Length)
        {
            return await RetryLaterAsync(session, source, file, entry, "Download incomplete.", cancellationToken);
        }

        if (!SftpIntakeRules.ContentMatches(type, content))
        {
            return await FailFileAsync(session, source, file, entry, "File content does not match its type.", cancellationToken);
        }

        Guid documentId;
        try
        {
            documentId = await _ingestor.IngestAsync(source.TenantId, file.Name, content, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await RetryLaterAsync(session, source, file, entry, $"Could not be imported: {ex.Message}", cancellationToken);
        }

        var imported = entry with { Status = SftpLedgerStatus.Imported, DocumentId = documentId, Attempts = 0, LastError = null, UpdatedOn = _clock.GetUtcNow() };
        return await PostActionAsync(session, source, file, imported, retry: false, cancellationToken);
    }

    /// <summary>Move, delete or leave an imported file. A failure keeps the ledger row, so the file is never imported twice.</summary>
    private async Task<SftpLedgerEntry> PostActionAsync(ISftpSession session, SftpSource source, SftpRemoteFile file, SftpLedgerEntry entry, bool retry, CancellationToken cancellationToken)
    {
        var s = source.Settings;
        var now = _clock.GetUtcNow();
        var documents = entry.DocumentId is { } id ? new[] { id } : Array.Empty<Guid>();
        try
        {
            var detail = s.AfterImport switch
            {
                SftpAfterImport.Move => $"Moved to {MoveInto(session, s.ProcessedFolder!, file, now)}.",
                SftpAfterImport.Delete => DeleteFile(session, file),
                _ => "Left on the server and tracked."
            };
            await LogAsync(source, file, retry ? EmailActivityResult.Skipped : EmailActivityResult.Imported, retry ? $"{detail} (after an earlier failure)" : detail, documents, cancellationToken);
            return entry with { Status = SftpLedgerStatus.Imported, LastError = null, PostActionFailingSince = null, UpdatedOn = now };
        }
        catch (SftpConnectorException ex)
        {
            var action = s.AfterImport == SftpAfterImport.Move ? "moved" : "deleted";
            if (!retry)
            {
                await LogAsync(source, file, EmailActivityResult.Imported, $"Imported, but the file could not be {action}: {ex.Message} Bold IDP will try again.", documents, cancellationToken);
            }

            _logger.LogWarning("SFTP source {SourceId}: an imported file could not be {Action}.", source.Id, action);
            return entry with { Status = SftpLedgerStatus.PostActionPending, LastError = ex.Message, PostActionFailingSince = entry.PostActionFailingSince ?? now, UpdatedOn = now };
        }
    }

    /// <summary>Transient problem: try again at the next poll, up to <see cref="SftpIntakeRules.MaxTransientAttempts"/> attempts in all.</summary>
    private async Task<SftpLedgerEntry> RetryLaterAsync(ISftpSession session, SftpSource source, SftpRemoteFile file, SftpLedgerEntry entry, string reason, CancellationToken cancellationToken)
    {
        var attempts = entry.Attempts + 1;
        if (attempts >= SftpIntakeRules.MaxTransientAttempts)
        {
            return await FailFileAsync(session, source, file, entry with { Attempts = attempts }, $"{reason.TrimEnd('.')}. Tried {attempts} times.", cancellationToken);
        }

        await LogAsync(source, file, EmailActivityResult.Failed, $"{reason.TrimEnd('.')}. Will retry ({attempts} of {SftpIntakeRules.MaxTransientAttempts}).", Array.Empty<Guid>(), cancellationToken);
        return entry with { Attempts = attempts, LastError = reason, UpdatedOn = _clock.GetUtcNow() };
    }

    /// <summary>Import failure: moved to the failed folder when one is set, otherwise left in place. Recorded so it is not retried until replaced.</summary>
    private async Task<SftpLedgerEntry> FailFileAsync(ISftpSession session, SftpSource source, SftpRemoteFile file, SftpLedgerEntry entry, string reason, CancellationToken cancellationToken)
    {
        var s = source.Settings;
        var now = _clock.GetUtcNow();
        string detail;
        if (s.FailedFolder is not null)
        {
            try
            {
                detail = $"{reason} Moved to {MoveInto(session, s.FailedFolder, file, now)}.";
            }
            catch (SftpConnectorException ex)
            {
                detail = $"{reason} It could not be moved to {s.FailedFolder}: {ex.Message}";
            }
        }
        else
        {
            detail = $"{reason} Left on the server.";
        }

        await LogAsync(source, file, EmailActivityResult.Failed, detail, Array.Empty<Guid>(), cancellationToken);
        return entry with { Status = SftpLedgerStatus.Failed, LastError = reason, UpdatedOn = now };
    }

    /// <summary>Moves into <paramref name="folder"/>, keeping the sub-path below the source folder and never overwriting. Returns the new path.</summary>
    private static string MoveInto(ISftpSession session, string folder, SftpRemoteFile file, DateTimeOffset now)
    {
        var destination = SftpPaths.Combine(folder, file.RelativePath);
        var targetFolder = SftpPaths.Parent(destination);
        session.EnsureDirectory(targetFolder);
        var target = SftpPaths.FreeName(session, targetFolder, file.Name, now);
        session.Rename(file.FullPath, target);
        return target;
    }

    private static string DeleteFile(ISftpSession session, SftpRemoteFile file)
    {
        session.Delete(file.FullPath);
        return "Deleted from the server.";
    }

    /// <summary>Drops rows of files that vanished before import, and rows of handled files gone for longer than the retention period.</summary>
    private void Prune(Dictionary<string, SftpLedgerEntry> ledger, HashSet<string> present, DateTimeOffset now)
    {
        var retention = TimeSpan.FromDays(Math.Max(1, _options.LedgerRetentionDays));
        foreach (var path in ledger.Keys.Where(p => !present.Contains(p)).ToArray())
        {
            var entry = ledger[path];
            if (entry.Status == SftpLedgerStatus.Seen || now - entry.UpdatedOn > retention)
            {
                ledger.Remove(path);
            }
        }
    }

    private string? PostActionWarning(SftpSourceSettings s, IEnumerable<SftpLedgerEntry> entries, DateTimeOffset now)
    {
        var limit = TimeSpan.FromHours(Math.Max(1, _options.PostActionWarningHours));
        var stuck = entries.Count(e => e.Status == SftpLedgerStatus.PostActionPending && e.PostActionFailingSince is { } since && now - since >= limit);
        if (stuck == 0)
        {
            return null;
        }

        var action = s.AfterImport == SftpAfterImport.Move ? $"moved to {s.ProcessedFolder}" : "deleted";
        return $"{stuck} imported file{(stuck == 1 ? string.Empty : "s")} could not be {action} for {limit.TotalHours:0} hours. Check the account's write permissions.";
    }

    private async Task FailSourceAsync(SftpSource source, string reason, SftpErrorCode code, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        await SaveOutcomeAsync(source, latest => latest.RecordFailure(reason, now, code == SftpErrorCode.HostKeyMismatch, code == SftpErrorCode.AuthFailed), isFailure: true, cancellationToken);
        await _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, now, "—", ActivitySubject, 0, EmailActivityResult.Failed, reason, Array.Empty<Guid>(), now), cancellationToken);
        _logger.LogWarning("SFTP source {SourceId} poll failed ({Code}).", source.Id, code);
    }

    /// <summary>
    /// Applies the cycle outcome to the latest stored copy. A failure is dropped when the source was edited, paused or
    /// resumed during the cycle, so an administrator's change always wins.
    /// </summary>
    private async Task SaveOutcomeAsync(SftpSource scanned, Action<SftpSource> outcome, bool isFailure, CancellationToken cancellationToken)
    {
        var latest = await _sources.GetAsync(scanned.TenantId, scanned.Id, cancellationToken);
        if (latest is null || isFailure && latest.UpdatedOn != scanned.UpdatedOn)
        {
            return;
        }

        outcome(latest);
        await _sources.SaveAsync(latest, cancellationToken);
    }

    private Task LogAsync(SftpSource source, SftpRemoteFile file, EmailActivityResult result, string detail, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken) =>
        _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, file.LastWriteUtc, file.FullPath, ActivitySubject, 1, result, detail, documentIds.ToArray(), _clock.GetUtcNow()), cancellationToken);
}

/// <summary>Finds due SFTP sources and runs one cycle for each, one cycle per source at a time.</summary>
public sealed class SftpIntakeScheduler
{
    private readonly ISftpSourceRepository _sources;
    private readonly IEmailSourceLock _lock;
    private readonly SftpIntakeProcessor _processor;
    private readonly TimeProvider _clock;
    private readonly ILogger<SftpIntakeScheduler> _logger;

    public SftpIntakeScheduler(ISftpSourceRepository sources, IEmailSourceLock sourceLock, SftpIntakeProcessor processor, TimeProvider clock, ILogger<SftpIntakeScheduler> logger)
    {
        _sources = sources;
        _lock = sourceLock;
        _processor = processor;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var polled = 0;
        foreach (var listed in await _sources.ListAllAsync(cancellationToken))
        {
            var source = listed;
            if (!source.IsDue(now))
            {
                continue;
            }

            using var handle = _lock.TryAcquire(source.Id);
            if (handle is null)
            {
                _logger.LogInformation("SFTP source {SourceId}: poll skipped, previous cycle still running.", source.Id);
                continue;
            }

            try
            {
                // Read again under the lock: another server may have finished this poll, or the source may have been changed or deleted.
                if (await _sources.GetAsync(source.TenantId, source.Id, cancellationToken) is not { } current || !current.IsDue(now))
                {
                    continue;
                }

                source = current;
                await _processor.RunAsync(source, cancellationToken);
                polled++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Polling SFTP source {SourceId} failed; it runs again at its next interval.", source.Id);
            }
        }

        return polled;
    }
}

/// <summary>Runs the SFTP scheduler every <see cref="SftpIntakeOptions.SchedulerTickSeconds"/> while <see cref="SftpIntakeOptions.Enabled"/>.</summary>
public sealed class SftpIntakeHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<SftpIntakeOptions> _options;
    private readonly ILogger<SftpIntakeHostedService> _logger;

    public SftpIntakeHostedService(IServiceScopeFactory scopes, IOptionsMonitor<SftpIntakeOptions> options, ILogger<SftpIntakeHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.CurrentValue.SchedulerTickSeconds)));
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<SftpIntakeScheduler>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SFTP pass failed; it will run again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
