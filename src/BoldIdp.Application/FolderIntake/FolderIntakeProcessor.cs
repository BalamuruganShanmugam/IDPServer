using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.FolderIntake;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.FolderIntake;

/// <summary>Scans one watched folder and imports its files (S-009D §4).</summary>
public sealed class FolderIntakeProcessor
{
    /// <summary>Shown as the "Subject" of folder rows in the shared Source activity log.</summary>
    public const string ActivitySubject = "Watched folder";

    private readonly IFolderSourceRepository _sources;
    private readonly IEmailActivityRepository _activity;
    private readonly IFolderFileSystem _files;
    private readonly IFolderDocumentIngestor _ingestor;
    private readonly IEmailIntakeState _state;
    private readonly FolderIntakeOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<FolderIntakeProcessor> _logger;

    public FolderIntakeProcessor(
        IFolderSourceRepository sources,
        IEmailActivityRepository activity,
        IFolderFileSystem files,
        IFolderDocumentIngestor ingestor,
        IEmailIntakeState state,
        IOptions<FolderIntakeOptions> options,
        TimeProvider clock,
        ILogger<FolderIntakeProcessor> logger)
    {
        _sources = sources;
        _activity = activity;
        _files = files;
        _ingestor = ingestor;
        _state = state;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Runs one scan. Folder problems set NeedsAttention instead of throwing.</summary>
    public async Task RunAsync(FolderSource source, CancellationToken cancellationToken = default)
    {
        source.RecordCheck(_clock.GetUtcNow());
        var (folder, pathError) = new FolderPathPolicy(_files, _options.AllowedRoots).Resolve(source.Path);
        if (folder is null)
        {
            await FailFolderAsync(source, pathError ?? "The folder is not allowed.", cancellationToken);
            return;
        }

        try
        {
            if (!_files.DirectoryExists(folder))
            {
                await FailFolderAsync(source, "Folder not found. It may have been renamed or removed.", cancellationToken);
                return;
            }

            var failedFolder = Path.Combine(folder, source.FailedFolder);
            var processedFolder = source.AfterImport == FolderAfterImport.Move && source.ProcessedFolder is not null ? Path.Combine(folder, source.ProcessedFolder) : null;
            _files.EnsureDirectory(failedFolder);
            if (processedFolder is not null) _files.EnsureDirectory(processedFolder);

            var excluded = new List<string> { failedFolder };
            if (processedFolder is not null) excluded.Add(processedFolder);

            var candidates = _files.ListFiles(folder, source.IncludeSubfolders, excluded)
                .Where(f => !f.IsHiddenOrSystem && !FolderIntakeRules.IsTemporary(f.Name))
                .OrderBy(f => f.LastWriteUtc)
                .Take(Math.Max(1, _options.MaxFilesPerScan))
                .ToArray();

            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await ProcessFileAsync(source, file, processedFolder, failedFolder, cancellationToken))
                {
                    return; // the folder was marked NeedsAttention; stop this scan
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            await FailFolderAsync(source, $"The server cannot read or change this folder: {ex.Message}", cancellationToken);
            return;
        }

        await SaveCheckAsync(source, cancellationToken);
    }

    /// <summary>Returns false when the scan must stop (the folder needs attention).</summary>
    private async Task<bool> ProcessFileAsync(FolderSource source, FolderFileInfo file, string? processedFolder, string failedFolder, CancellationToken cancellationToken)
    {
        var key = $"{file.FullPath}|{file.Length}|{file.LastWriteUtc.UtcTicks}";
        var type = FolderIntakeRules.TypeOf(file.Name);
        if (type is null || !source.FileTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
        {
            await SkipOnceAsync(source, file, key, "File type not selected for this folder.", cancellationToken);
            return true;
        }

        if (!FolderIntakeRules.MatchesPattern(file.Name, source.NamePattern))
        {
            await SkipOnceAsync(source, file, key, $"File name does not match \"{source.NamePattern}\".", cancellationToken);
            return true;
        }

        // Half-copied scans: wait until the file has not changed for the settle time.
        if (_clock.GetUtcNow() - file.LastWriteUtc < TimeSpan.FromSeconds(source.SettleSeconds))
        {
            return true;
        }

        var maxBytes = Math.Max(1, _options.MaxFileSizeMb) * 1024L * 1024L;
        if (file.Length == 0 || file.Length > maxBytes)
        {
            var reason = file.Length == 0 ? "Empty file." : $"Larger than the {_options.MaxFileSizeMb} MB limit.";
            return await MoveToFailedAsync(source, file, key, failedFolder, reason, cancellationToken);
        }

        byte[]? content;
        try
        {
            content = await _files.TryReadExclusiveAsync(file.FullPath, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return true; // removed between listing and reading
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }

        if (content is null)
        {
            return true; // still open in another program; next scan
        }

        Guid documentId;
        try
        {
            documentId = await _ingestor.IngestAsync(source.TenantId, file.Name, content, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var attempts = _state.RecordFailure(source.Id, key);
            _logger.LogWarning("Watched folder {SourceId}: a file failed to import (attempt {Attempt}).", source.Id, attempts);
            if (attempts >= source.MaxRetries)
            {
                return await MoveToFailedAsync(source, file, key, failedFolder, $"Could not be imported: {ex.Message} Tried {attempts} time{(attempts == 1 ? string.Empty : "s")}", cancellationToken);
            }

            await LogAsync(source, file, EmailActivityResult.Failed, $"Could not be imported: {ex.Message} Will retry ({attempts} of {source.MaxRetries}).", Array.Empty<Guid>(), cancellationToken);
            return true;
        }

        try
        {
            string detail;
            if (processedFolder is not null)
            {
                var moved = _files.MoveToFolder(file.FullPath, processedFolder);
                detail = $"Moved to {source.ProcessedFolder}" + (Path.GetFileName(moved) != file.Name ? $" as {Path.GetFileName(moved)}." : ".");
            }
            else
            {
                _files.Delete(file.FullPath);
                detail = "File deleted from the folder.";
            }

            _state.Forget(source.Id, key);
            await LogAsync(source, file, EmailActivityResult.Imported, detail, new[] { documentId }, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // The document is in Bold IDP but the file stayed. Stop the folder so the next scan cannot import it twice.
            await LogAsync(source, file, EmailActivityResult.Failed, $"Imported, but the file could not be {(processedFolder is null ? "deleted" : "moved")}: {ex.Message}", new[] { documentId }, cancellationToken);
            await FailFolderAsync(source, $"The server imported \"{file.Name}\" but could not {(processedFolder is null ? "delete" : "move")} it. Give the server account Modify rights on the folder, remove the file, then click Check again.", cancellationToken);
            return false;
        }
    }

    private async Task<bool> MoveToFailedAsync(FolderSource source, FolderFileInfo file, string key, string failedFolder, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var moved = _files.MoveToFolder(file.FullPath, failedFolder);
            _state.Forget(source.Id, key);
            await LogAsync(source, file, EmailActivityResult.Failed, $"{reason.TrimEnd('.')}. Moved to {source.FailedFolder}" + (Path.GetFileName(moved) != file.Name ? $" as {Path.GetFileName(moved)}." : "."), Array.Empty<Guid>(), cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            await FailFolderAsync(source, $"\"{file.Name}\" failed and could not be moved to {source.FailedFolder}: {ex.Message}", cancellationToken);
            return false;
        }
    }

    private async Task SkipOnceAsync(FolderSource source, FolderFileInfo file, string key, string reason, CancellationToken cancellationToken)
    {
        if (_state.TryMarkSkipped(source.Id, key))
        {
            await LogAsync(source, file, EmailActivityResult.Skipped, reason, Array.Empty<Guid>(), cancellationToken);
        }
    }

    private async Task FailFolderAsync(FolderSource source, string reason, CancellationToken cancellationToken)
    {
        source.MarkNeedsAttention(reason, _clock.GetUtcNow());
        await SaveCheckAsync(source, cancellationToken);
        await _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, _clock.GetUtcNow(), "—", ActivitySubject, 0, EmailActivityResult.Failed, reason, Array.Empty<Guid>(), _clock.GetUtcNow()), cancellationToken);
        _logger.LogWarning("Watched folder {SourceId} needs attention.", source.Id);
    }

    /// <summary>Saves the scan outcome onto the latest stored copy, so an edit or pause made during the scan is kept.</summary>
    private async Task SaveCheckAsync(FolderSource scanned, CancellationToken cancellationToken)
    {
        var latest = await _sources.GetAsync(scanned.TenantId, scanned.Id, cancellationToken);
        if (latest is null)
        {
            return;
        }

        if (!ReferenceEquals(latest, scanned))
        {
            latest.RecordCheck(scanned.LastCheckedOn ?? _clock.GetUtcNow());
            if (scanned.ConnectionError is not null && latest.ConnectionError is null && string.Equals(latest.Path, scanned.Path, StringComparison.OrdinalIgnoreCase))
            {
                latest.MarkNeedsAttention(scanned.ConnectionError, _clock.GetUtcNow());
            }
        }

        await _sources.SaveAsync(latest, cancellationToken);
    }

    private Task LogAsync(FolderSource source, FolderFileInfo file, EmailActivityResult result, string detail, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken) =>
        _activity.AddAsync(new EmailActivity(Guid.NewGuid(), source.TenantId, source.Id, source.Name, file.LastWriteUtc, file.Name, ActivitySubject, 1, result, detail, documentIds.ToArray(), _clock.GetUtcNow()), cancellationToken);
}

/// <summary>Finds due folders and scans each one once, one scan per folder at a time.</summary>
public sealed class FolderIntakeScheduler
{
    private readonly IFolderSourceRepository _sources;
    private readonly IEmailSourceLock _lock;
    private readonly FolderIntakeProcessor _processor;
    private readonly TimeProvider _clock;
    private readonly ILogger<FolderIntakeScheduler> _logger;

    public FolderIntakeScheduler(IFolderSourceRepository sources, IEmailSourceLock sourceLock, FolderIntakeProcessor processor, TimeProvider clock, ILogger<FolderIntakeScheduler> logger)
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
        var scanned = 0;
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
                scanned++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scanning watched folder {SourceId} failed; it runs again at its next interval.", source.Id);
            }
        }

        return scanned;
    }
}

/// <summary>Runs the folder scheduler every <see cref="FolderIntakeOptions.TickSeconds"/> while allowed roots are configured.</summary>
public sealed class FolderIntakeHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<FolderIntakeOptions> _options;
    private readonly ILogger<FolderIntakeHostedService> _logger;

    public FolderIntakeHostedService(IServiceScopeFactory scopes, IOptionsMonitor<FolderIntakeOptions> options, ILogger<FolderIntakeHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.CurrentValue.TickSeconds)));
        do
        {
            if (!_options.CurrentValue.IsEnabled)
            {
                continue;
            }

            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<FolderIntakeScheduler>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Watched folder pass failed; it will run again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
