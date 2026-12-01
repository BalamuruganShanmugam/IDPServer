using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.FolderIntake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Graph.Models;

namespace BoldIdp.Application.FolderIntake;

/// <summary>Commands and queries for watched folders (S-009D §5). Tenant comes from <see cref="ITenantProvider"/> (ST-001).</summary>
public sealed class FolderSourceService
{
    private const int TodayActivityScan = 1000;

    private readonly IFolderSourceRepository _sources;
    private readonly IEmailActivityRepository _activity;
    private readonly IFolderFileSystem _files;
    private readonly ITenantProvider _tenant;
    private readonly FolderIntakeOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<FolderSourceService> _logger;

    public FolderSourceService(
        IFolderSourceRepository sources,
        IEmailActivityRepository activity,
        IFolderFileSystem files,
        ITenantProvider tenant,
        IOptions<FolderIntakeOptions> options,
        TimeProvider clock,
        ILogger<FolderSourceService> logger)
    {
        _sources = sources;
        _activity = activity;
        _files = files;
        _tenant = tenant;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    private Guid TenantId => _tenant.GetTenantId();

    private FolderPathPolicy Policy => new(_files, _options.AllowedRoots);

    public FolderIntakeSettingsDto GetSettings() =>
        new(_options.IsEnabled, Policy.Roots, FolderIntakeRules.FileTypes, _options.MaxFileSizeMb);

    public async Task<IReadOnlyList<FolderSourceDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var sources = (await _sources.ListAsync(TenantId, cancellationToken)).OrderBy(s => s.CreatedOn).ToArray();
        var result = new List<FolderSourceDto>(sources.Length);
        foreach (var source in sources)
        {
            result.Add(FolderSourceDto.From(source, await ImportedTodayAsync(source.Id, cancellationToken)));
        }

        return result;
    }

    public async Task<FolderSourceDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        return FolderSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    public async Task<FolderSourceDto> CreateAsync(FolderSourceRequest request, CancellationToken cancellationToken = default)
    {
        var settings = await ValidateAsync(request, null, cancellationToken);
        var source = FolderSource.Create(TenantId, settings, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        _logger.LogInformation("Watched folder {SourceId} created.", source.Id);
        return FolderSourceDto.From(source, 0);
    }

    public async Task<FolderSourceDto> UpdateAsync(Guid id, FolderSourceRequest request, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        var settings = await ValidateAsync(request, id, cancellationToken);
        var pathChanged = !string.Equals(settings.Path, source.Path, StringComparison.OrdinalIgnoreCase);
        source.Update(settings, _clock.GetUtcNow());
        if (pathChanged)
        {
            source.CheckAgain(_clock.GetUtcNow());
        }

        await _sources.SaveAsync(source, cancellationToken);
        _logger.LogInformation("Watched folder {SourceId} updated.", source.Id);
        return FolderSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await _sources.DeleteAsync(TenantId, id, cancellationToken))
        {
            throw new FolderSourceNotFoundException(id);
        }

        _logger.LogInformation("Watched folder {SourceId} removed. Files in the folder were left as they are.", id);
    }

    public Task<FolderSourceDto> PauseAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.Pause(now), cancellationToken);

    public Task<FolderSourceDto> ResumeAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.Resume(now), cancellationToken);

    /// <summary>Clears "Needs attention" and scans at the next tick.</summary>
    public Task<FolderSourceDto> CheckAgainAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.CheckAgain(now), cancellationToken);

    /// <summary>Checks a folder before saving. Never moves, reads or imports files.</summary>
    public Task<FolderTestResultDto> TestAsync(FolderSourceRequest request, CancellationToken cancellationToken = default)
    {
        var checks = new List<FolderCheckDto>();
        var (folder, error) = Policy.Resolve(request.Path);
        checks.Add(new FolderCheckDto("Allowed folder", folder is not null, error ?? "The folder is inside an allowed folder."));
        if (folder is null)
        {
            return Task.FromResult(new FolderTestResultDto(false, checks));
        }

        if (!_files.DirectoryExists(folder))
        {
            checks.Add(new FolderCheckDto("Folder exists", false, "Folder not found on the server."));
            return Task.FromResult(new FolderTestResultDto(false, checks));
        }

        checks.Add(new FolderCheckDto("Folder exists", true, null));

        IReadOnlyList<FolderFileInfo> files;
        try
        {
            files = _files.ListFiles(folder, request.IncludeSubfolders, ExcludedFolders(folder, request));
            checks.Add(new FolderCheckDto("Server can read", true, null));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            checks.Add(new FolderCheckDto("Server can read", false, $"The server account cannot list this folder: {ex.Message}"));
            return Task.FromResult(new FolderTestResultDto(false, checks));
        }

        var canWrite = _files.CanWrite(folder);
        var action = string.Equals(request.AfterImport, nameof(FolderAfterImport.Delete), StringComparison.OrdinalIgnoreCase) ? "delete" : "move";
        checks.Add(new FolderCheckDto("Server can change files", canWrite,
            canWrite ? null : $"The server account needs Modify rights to {action} imported files."));

        var types = (request.FileTypes ?? Array.Empty<string>()).ToArray();
        var waiting = files.Count(f => !f.IsHiddenOrSystem && !FolderIntakeRules.IsTemporary(f.Name)
            && FolderIntakeRules.TypeOf(f.Name) is { } t && types.Contains(t, StringComparer.OrdinalIgnoreCase)
            && FolderIntakeRules.MatchesPattern(f.Name, request.NamePattern));
        checks.Add(new FolderCheckDto("Files waiting", true, waiting == 0 ? "No matching files right now." : $"{waiting} matching file{(waiting == 1 ? string.Empty : "s")} will be imported."));

        return Task.FromResult(new FolderTestResultDto(checks.All(c => c.Passed), checks));
    }

    /// <summary>Lists subfolders for the folder picker. With no path, lists the allowed roots.</summary>
    public FolderBrowseDto Browse(string? path)
    {
        var policy = Policy;
        if (string.IsNullOrWhiteSpace(path))
        {
            var roots = policy.Roots.Where(_files.DirectoryExists).ToArray();
            return new FolderBrowseDto(null, null, roots.Length > 0 ? roots : policy.Roots);
        }

        var (folder, error) = policy.Resolve(path);
        if (folder is null)
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", error ?? "The folder is not allowed.") });
        }

        if (!_files.DirectoryExists(folder))
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", "Folder not found on the server.") });
        }

        var parentPath = System.IO.Path.GetDirectoryName(folder);
        var parent = policy.Roots.Contains(folder, StringComparer.OrdinalIgnoreCase) || parentPath is null || !policy.IsAllowed(parentPath) ? null : parentPath;
        IReadOnlyList<string> children;
        try
        {
            children = _files.ListDirectories(folder).Where(d => !_files.IsReparsePoint(d)).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", $"The server cannot list this folder: {ex.Message}") });
        }

        return new FolderBrowseDto(folder, parent, children);
    }

    private async Task<FolderSourceSettings> ValidateAsync(FolderSourceRequest request, Guid? currentId, CancellationToken cancellationToken)
    {
        var settings = ToSettings(request);
        FolderSource.Validate(settings);

        var (folder, error) = Policy.Resolve(settings.Path);
        if (folder is null)
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", error ?? "The folder is not allowed.") });
        }

        if (!_files.DirectoryExists(folder))
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", "Folder not found on the server.") });
        }

        foreach (var other in await _sources.ListAllAsync(cancellationToken))
        {
            if (other.Id == currentId)
            {
                continue;
            }

            var otherPath = Policy.Resolve(other.Path).Path ?? other.Path;
            if (Overlaps(folder, otherPath, settings.IncludeSubfolders) || Overlaps(otherPath, folder, other.IncludeSubfolders))
            {
                var owner = other.TenantId == TenantId ? $"\"{other.Name}\"" : "another workspace";
                throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("path", $"This folder is already watched by {owner}.") });
            }
        }

        return settings with { Path = folder };
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="watched"/> or, for a recursive watch, below it.</summary>
    private static bool Overlaps(string path, string watched, bool watchedRecursive)
    {
        if (string.Equals(path.TrimEnd('\\', '/'), watched.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!watchedRecursive)
        {
            return false;
        }

        var prefix = watched.EndsWith(System.IO.Path.DirectorySeparatorChar) ? watched : watched + System.IO.Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyCollection<string> ExcludedFolders(string folder, FolderSourceRequest request)
    {
        var excluded = new List<string>();
        if (FolderIntakeRules.IsSingleFolderName(request.FailedFolder)) excluded.Add(System.IO.Path.Combine(folder, request.FailedFolder.Trim()));
        if (FolderIntakeRules.IsSingleFolderName(request.ProcessedFolder)) excluded.Add(System.IO.Path.Combine(folder, request.ProcessedFolder!.Trim()));
        return excluded;
    }

    private static FolderSourceSettings ToSettings(FolderSourceRequest request)
    {
        if (!Enum.TryParse<FolderAfterImport>(request.AfterImport, ignoreCase: true, out var afterImport) || !Enum.IsDefined(afterImport))
        {
            throw new FolderSourceValidationException(new[] { new FolderSourceValidationError("afterImport", "Choose Move or Delete.") });
        }

        return new FolderSourceSettings(
            request.Name ?? string.Empty,
            request.Path ?? string.Empty,
            request.IncludeSubfolders,
            request.FileTypes ?? Array.Empty<string>(),
            request.NamePattern,
            request.SettleSeconds,
            afterImport,
            request.ProcessedFolder,
            request.FailedFolder ?? string.Empty,
            request.MaxRetries,
            request.PollIntervalMinutes,
            request.Enabled);
    }

    private async Task<FolderSourceDto> ChangeAsync(Guid id, Action<FolderSource, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var source = await RequireAsync(id, cancellationToken);
        change(source, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        return FolderSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    private async Task<FolderSource> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await _sources.GetAsync(TenantId, id, cancellationToken) ?? throw new FolderSourceNotFoundException(id);

    private async Task<int> ImportedTodayAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        var startOfDay = new DateTimeOffset(_clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var (items, _) = await _activity.ListAsync(TenantId, sourceId, 1, TodayActivityScan, cancellationToken);
        return items.Count(a => a.Result == EmailActivityResult.Imported && a.OccurredOn >= startOfDay);
    }
}
