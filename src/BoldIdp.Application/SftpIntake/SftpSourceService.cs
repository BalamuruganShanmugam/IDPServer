using BoldIdp.Application.Abstractions;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.SftpIntake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.SftpIntake;

/// <summary>Commands and queries for SFTP sources (S-009F). Tenant comes from <see cref="ITenantProvider"/>.</summary>
public sealed class SftpSourceService
{
    private const int TodayActivityScan = 1000;
    private const string ProbePrefix = ".boldidp-test-";

    private readonly ISftpSourceRepository _sources;
    private readonly ISftpLedger _ledger;
    private readonly IEmailActivityRepository _activity;
    private readonly ISftpConnector _connector;
    private readonly ISftpSecretProtector _protector;
    private readonly ISecretResolver _secretResolver;
    private readonly ITenantProvider _tenant;
    private readonly SftpIntakeOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<SftpSourceService> _logger;
    private readonly SftpHostPolicy _hosts;

    public SftpSourceService(
        ISftpSourceRepository sources,
        ISftpLedger ledger,
        IEmailActivityRepository activity,
        ISftpConnector connector,
        ISftpSecretProtector protector,
        ISecretResolver secretResolver,
        ITenantProvider tenant,
        IOptions<SftpIntakeOptions> options,
        TimeProvider clock,
        ILogger<SftpSourceService> logger,
        SftpHostPolicy hosts)
    {
        _sources = sources;
        _ledger = ledger;
        _activity = activity;
        _connector = connector;
        _protector = protector;
        _secretResolver = secretResolver;
        _tenant = tenant;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _hosts = hosts;
    }

    private Guid TenantId => _tenant.GetTenantId();

    public SftpIntakeSettingsDto GetSettings() => new(true, _options.MaxFileSizeMb, SftpIntakeRules.FileTypes);

    public async Task<IReadOnlyList<SftpSourceDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var sources = (await _sources.ListAsync(TenantId, cancellationToken)).OrderBy(s => s.CreatedOn).ToArray();
        var result = new List<SftpSourceDto>(sources.Length);
        foreach (var source in sources)
        {
            result.Add(SftpSourceDto.From(source, await ImportedTodayAsync(source.Id, cancellationToken)));
        }

        return result;
    }

    public async Task<SftpSourceDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        return SftpSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    public async Task<SftpSourceDto> CreateAsync(SftpSourceRequest request, CancellationToken cancellationToken = default)
    {
        var resolved = Resolve(request, saved: null);
        await EnsureUniqueNameAsync(resolved.Settings.Name, null, cancellationToken);
        await EnsureHostAllowedAsync(resolved.Settings, cancellationToken);
        var source = SftpSource.Create(TenantId, resolved.Settings, resolved.Secrets, request.Enabled, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        _logger.LogInformation("SFTP source {SourceId} created.", source.Id);
        return SftpSourceDto.From(source, 0);
    }

    public async Task<SftpSourceDto> UpdateAsync(Guid id, SftpSourceRequest request, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        var resolved = Resolve(request, source);
        await EnsureUniqueNameAsync(resolved.Settings.Name, id, cancellationToken);
        await EnsureHostAllowedAsync(resolved.Settings, cancellationToken);
        source.Update(resolved.Settings, resolved.Secrets, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        _logger.LogInformation("SFTP source {SourceId} updated.", source.Id);
        return SftpSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    private async Task EnsureHostAllowedAsync(SftpSourceSettings settings, CancellationToken cancellationToken)
    {
        if (SftpIntakeRules.HostError(settings.Host) is null && await _hosts.RefusalAsync(settings.Host, settings.Port, cancellationToken) is { } refusal)
        {
            throw SftpSourceValidationException.For("host", refusal);
        }
    }

    /// <summary>Stops polling and deletes the stored credentials and file ledger. Files on the server are not changed.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await _sources.DeleteAsync(TenantId, id, cancellationToken))
        {
            throw new SftpSourceNotFoundException(id);
        }

        await _ledger.DeleteSourceAsync(id, cancellationToken);
        _logger.LogInformation("SFTP source {SourceId} deleted. Files on the server were left as they are.", id);
    }

    public Task<SftpSourceDto> PauseAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.Pause(now), cancellationToken);

    /// <summary>Starts a Draft source, resumes a Paused one, or restarts one in Error.</summary>
    public Task<SftpSourceDto> ResumeAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.Resume(now), cancellationToken);

    public Task<SftpSourceDto> PollNowAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, (s, now) => s.PollNow(now), cancellationToken);

    /// <summary>
    /// Runs every check the poller depends on (S-009F §11). Writes and removes one small probe file to prove write access;
    /// never reads, moves or imports documents.
    /// </summary>
    public async Task<SftpTestResultDto> TestAsync(SftpSourceRequest request, CancellationToken cancellationToken = default)
    {
        var saved = request.Id is { } id ? await RequireAsync(id, cancellationToken) : null;
        var resolved = Resolve(request, saved);
        // Normalised exactly as a saved source would be (trimmed host, folder paths without trailing slash).
        var s = SftpSource.Create(TenantId, resolved.Settings, resolved.Secrets, start: false, _clock.GetUtcNow()).Settings;
        var checks = new List<SftpCheckDto>();
        SftpHostKey? presented = null;
        var changed = false;

        ISftpSession session;
        try
        {
            session = await _connector.ConnectAsync(await TestConnectionAsync(s, resolved.Plain, cancellationToken), cancellationToken);
        }
        catch (SftpConnectorException ex)
        {
            presented = ex.PresentedKey;
            switch (ex.Code)
            {
                case SftpErrorCode.HostKeyMismatch:
                    checks.Add(SftpCheckDto.Passed("Host reachable", $"{s.Host}:{s.Port}"));
                    checks.Add(SftpCheckDto.Failed("Host key", "Server identity verification failed. The server presented a different key than the one saved."));
                    changed = true;
                    break;
                case SftpErrorCode.AuthFailed:
                    checks.Add(SftpCheckDto.Passed("Host reachable", $"{s.Host}:{s.Port}"));
                    checks.Add(HostKeyCheck(s));
                    checks.Add(SftpCheckDto.Failed("Authentication", ex.Message));
                    break;
                default:
                    checks.Add(SftpCheckDto.Failed("Host reachable", ex.Message));
                    break;
            }

            return Result(checks, presented, changed);
        }

        using (session)
        {
            presented = session.HostKey;
            checks.Add(SftpCheckDto.Passed("Host reachable", $"{s.Host}:{s.Port}"));
            checks.Add(HostKeyCheck(s));
            checks.Add(SftpCheckDto.Passed("Authentication"));

            if (!TryRun(() => session.DirectoryExists(s.SourceFolder), out var exists, out var error) || !exists)
            {
                checks.Add(SftpCheckDto.Failed("Source folder", error ?? "Source folder does not exist."));
                return Result(checks, presented, changed);
            }

            if (TryRun(() => session.ListFiles(s.SourceFolder, recursive: false, maxDepth: 0, ExcludedFolders(s)), out var files, out error))
            {
                var waiting = files!.Count(f => !SftpIntakeRules.IsTemporary(f.Name) && SftpIntakeRules.TypeOf(f.Name) is not null && f.Length > 0);
                checks.Add(SftpCheckDto.Passed("Source folder accessible", waiting == 0 ? "No supported files right now." : $"{waiting} supported file{(waiting == 1 ? string.Empty : "s")} found."));
            }
            else
            {
                checks.Add(SftpCheckDto.Failed("Source folder accessible", error));
                return Result(checks, presented, changed);
            }

            var probeName = ProbePrefix + Guid.NewGuid().ToString("N");
            if (s.AfterImport == SftpAfterImport.Move && s.ProcessedFolder is not null)
            {
                checks.Add(Probe("Processed folder writable", session, () =>
                {
                    var inSource = SftpPaths.Combine(s.SourceFolder, probeName);
                    var moved = SftpPaths.Combine(s.ProcessedFolder!, probeName);
                    session.WriteSmallFile(inSource, Probe());
                    session.EnsureDirectory(s.ProcessedFolder!);
                    try
                    {
                        session.Rename(inSource, moved);
                    }
                    catch
                    {
                        TryDelete(session, inSource);
                        throw;
                    }

                    session.Delete(moved);
                }));
            }
            else if (s.AfterImport == SftpAfterImport.Delete)
            {
                checks.Add(Probe("Delete allowed", session, () =>
                {
                    var inSource = SftpPaths.Combine(s.SourceFolder, probeName);
                    session.WriteSmallFile(inSource, Probe());
                    session.Delete(inSource);
                }));
            }

            if (s.FailedFolder is not null)
            {
                checks.Add(Probe("Failed folder writable", session, () =>
                {
                    var inFailed = SftpPaths.Combine(s.FailedFolder!, probeName);
                    session.EnsureDirectory(s.FailedFolder!);
                    session.WriteSmallFile(inFailed, Probe());
                    session.Delete(inFailed);
                }));
            }
        }

        return Result(checks, presented, changed);
    }

    /// <summary>Plain credentials for a connection. Kept in memory only; never logged or returned.</summary>
    internal static PlainSecrets Unprotect(ISftpSecretProtector protector, SftpSourceSecrets secrets) => new(
        secrets.ProtectedPassword is null ? null : protector.Unprotect(secrets.ProtectedPassword),
        secrets.ProtectedPrivateKey is null ? null : protector.Unprotect(secrets.ProtectedPrivateKey),
        secrets.ProtectedPassphrase is null ? null : protector.Unprotect(secrets.ProtectedPassphrase));

    internal static readonly Guid DefaultIntegrationsTenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    internal static async Task<string?> ResolvePasswordAsync(ISecretResolver resolver, Guid tenantId, string? password, CancellationToken cancellationToken)
    {
        if (password is null || !password.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
        {
            return password;
        }

        try
        {
            return await resolver.ResolveSecretAsync(tenantId, password, cancellationToken);
        }
        catch (InvalidOperationException) when (tenantId != DefaultIntegrationsTenantId)
        {
            return await resolver.ResolveSecretAsync(DefaultIntegrationsTenantId, password, cancellationToken);
        }
    }

    internal async Task<PlainSecrets> ResolveSecretsAsync(Guid tenantId, PlainSecrets plain, CancellationToken cancellationToken) => new(
        await ResolvePasswordAsync(_secretResolver, tenantId, plain.Password, cancellationToken),
        plain.PrivateKey,
        plain.Passphrase);

    internal static SftpConnectionRequest ConnectionFor(SftpSourceSettings s, PlainSecrets plain, TimeSpan connectTimeout, TimeSpan operationTimeout) => new(
        s.Host, s.Port, s.Username, s.AuthMethod,
        SftpIntakeRules.UsesPassword(s.AuthMethod) ? plain.Password : null,
        SftpIntakeRules.UsesKey(s.AuthMethod) ? plain.PrivateKey : null,
        SftpIntakeRules.UsesKey(s.AuthMethod) ? plain.Passphrase : null,
        s.HostKeyFingerprint,
        connectTimeout,
        operationTimeout);

    internal static IReadOnlyCollection<string> ExcludedFolders(SftpSourceSettings s)
    {
        var excluded = new List<string>();
        if (s.AfterImport == SftpAfterImport.Move && s.ProcessedFolder is not null) excluded.Add(s.ProcessedFolder);
        if (s.FailedFolder is not null) excluded.Add(s.FailedFolder);
        return excluded;
    }

    internal sealed record PlainSecrets(string? Password, string? PrivateKey, string? Passphrase);

    private sealed record Resolved(SftpSourceSettings Settings, SftpSourceSecrets Secrets, PlainSecrets Plain);

    /// <summary>
    /// Builds settings and credentials from a request. A secret left empty keeps the saved one, unless the host, port or user name
    /// changed: a saved secret is never sent to a place it was not entered for. A new key never reuses the saved passphrase.
    /// Collects every field error before throwing.
    /// </summary>
    private Resolved Resolve(SftpSourceRequest request, SftpSource? saved)
    {
        var errors = new List<SftpSourceValidationError>();
        if (!Enum.TryParse<SftpAuthMethod>(request.AuthMethod, ignoreCase: true, out var method) || !Enum.IsDefined(method))
        {
            errors.Add(new SftpSourceValidationError("authMethod", "Choose Password, SSH private key, or both."));
            method = SftpAuthMethod.Password;
        }

        if (!Enum.TryParse<SftpAfterImport>(request.AfterImport, ignoreCase: true, out var afterImport) || !Enum.IsDefined(afterImport))
        {
            errors.Add(new SftpSourceValidationError("afterImport", "Choose Move, Delete or Leave."));
            afterImport = SftpAfterImport.Move;
        }

        var settings = new SftpSourceSettings(
            request.Name ?? string.Empty,
            request.Description,
            request.Host ?? string.Empty,
            request.Port,
            request.Username ?? string.Empty,
            method,
            request.HostKeyFingerprint,
            request.SourceFolder ?? string.Empty,
            request.IncludeSubfolders,
            afterImport,
            request.ProcessedFolder,
            request.FailedFolder,
            request.PollIntervalMinutes);
        try
        {
            SftpSource.Validate(settings);
        }
        catch (SftpSourceValidationException ex)
        {
            errors.AddRange(ex.Errors);
        }

        var usesPassword = SftpIntakeRules.UsesPassword(method);
        var usesKey = SftpIntakeRules.UsesKey(method);
        var newPassword = string.IsNullOrEmpty(request.Password) ? null : request.Password;
        var newKey = string.IsNullOrWhiteSpace(request.PrivateKey) ? null : request.PrivateKey;
        var newPassphrase = string.IsNullOrEmpty(request.PrivateKeyPassphrase) ? null : request.PrivateKeyPassphrase;
        var moved = saved is not null && (!string.Equals(saved.Settings.Host.Trim(), settings.Host.Trim(), StringComparison.OrdinalIgnoreCase)
            || saved.Settings.Port != settings.Port || saved.Settings.Username.Trim() != settings.Username.Trim());
        var savedPlain = saved is null || moved ? new PlainSecrets(null, null, null) : Unprotect(_protector, saved.Secrets);

        var password = usesPassword ? newPassword ?? savedPlain.Password : null;
        var key = usesKey ? newKey ?? savedPlain.PrivateKey : null;
        var passphrase = usesKey ? newPassphrase ?? (newKey is null ? savedPlain.Passphrase : null) : null;

        if (usesPassword && password is null) errors.Add(new SftpSourceValidationError("password", moved ? "The host, port or user name changed. Enter the password again." : "Enter the password."));
        if (usesKey && key is null) errors.Add(new SftpSourceValidationError("privateKey", moved ? "The host, port or user name changed. Choose the private key file again." : "Choose the private key file."));
        if (newKey is not null && System.Text.Encoding.UTF8.GetByteCount(newKey) > SftpIntakeRules.MaxKeyBytes)
        {
            errors.Add(new SftpSourceValidationError("privateKey", "The key file is larger than 16 KB. Choose a private key file."));
        }

        SftpKeyInfo? keyInfo = null;
        if (usesKey && key is not null && errors.All(e => e.Field != "privateKey"))
        {
            try
            {
                keyInfo = _connector.InspectKey(key, passphrase);
            }
            catch (SftpSourceValidationException ex)
            {
                errors.AddRange(ex.Errors);
            }
        }

        if (errors.Count > 0)
        {
            throw new SftpSourceValidationException(errors);
        }

        var old = saved?.Secrets ?? SftpSourceSecrets.None;
        var secrets = new SftpSourceSecrets(
            !usesPassword ? null : newPassword is not null ? _protector.Protect(newPassword) : old.ProtectedPassword,
            !usesKey ? null : newKey is not null ? _protector.Protect(newKey) : old.ProtectedPrivateKey,
            !usesKey || passphrase is null ? null : newPassphrase is not null ? _protector.Protect(newPassphrase) : old.ProtectedPassphrase,
            !usesKey ? null : keyInfo?.Description ?? old.PrivateKeyInfo);
        if (saved is not null && secrets == old)
        {
            secrets = old; // same object: the aggregate sees no credential change
        }

        return new Resolved(settings, secrets, new PlainSecrets(password, key, passphrase));
    }

    private async Task<SftpConnectionRequest> TestConnectionAsync(SftpSourceSettings s, PlainSecrets plain, CancellationToken cancellationToken)
    {
        var resolvedPlain = await ResolveSecretsAsync(TenantId, plain, cancellationToken);
        return ConnectionFor(s, resolvedPlain, TimeSpan.FromSeconds(Math.Max(1, _options.TestTimeoutSeconds)), TimeSpan.FromSeconds(Math.Max(1, _options.OperationTimeoutSeconds)));
    }

    private static SftpCheckDto HostKeyCheck(SftpSourceSettings s) =>
        SftpIntakeRules.NormalizeFingerprint(s.HostKeyFingerprint).Value is { } expected
            ? SftpCheckDto.Passed("Host key", $"Verified ({expected})")
            : SftpCheckDto.Warning("Host key", "Not verified. Trust the key shown to verify it on every connection.");

    private static SftpTestResultDto Result(List<SftpCheckDto> checks, SftpHostKey? presented, bool changed) => new(
        checks.All(c => c.Status != "Failed"),
        presented is null ? null : new SftpHostKeyDto(presented.KeyType, presented.Fingerprint),
        changed,
        checks);

    private static byte[] Probe() => System.Text.Encoding.ASCII.GetBytes("Bold IDP connection test. Safe to delete.");

    private static SftpCheckDto Probe(string name, ISftpSession session, Action action)
    {
        try
        {
            action();
            return SftpCheckDto.Passed(name);
        }
        catch (SftpConnectorException ex)
        {
            return SftpCheckDto.Failed(name, ex.Code == SftpErrorCode.PermissionDenied ? "Permission denied." : ex.Message);
        }
    }

    private static void TryDelete(ISftpSession session, string path)
    {
        try
        {
            session.Delete(path);
        }
        catch (SftpConnectorException)
        {
            // best effort; the probe name is unique and harmless
        }
    }

    private static bool TryRun<T>(Func<T> action, out T? value, out string? error)
    {
        try
        {
            value = action();
            error = null;
            return true;
        }
        catch (SftpConnectorException ex)
        {
            value = default;
            error = ex.Code == SftpErrorCode.PermissionDenied ? "Permission denied." : ex.Message;
            return false;
        }
    }

    private async Task EnsureUniqueNameAsync(string name, Guid? currentId, CancellationToken cancellationToken)
    {
        var trimmed = name.Trim();
        var clash = (await _sources.ListAsync(TenantId, cancellationToken))
            .Any(s => s.Id != currentId && string.Equals(s.Settings.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (clash)
        {
            throw SftpSourceValidationException.For("name", "Another SFTP source already uses this name.");
        }
    }

    private async Task<SftpSourceDto> ChangeAsync(Guid id, Action<SftpSource, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var source = await RequireAsync(id, cancellationToken);
        change(source, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        return SftpSourceDto.From(source, await ImportedTodayAsync(id, cancellationToken));
    }

    private async Task<SftpSource> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await _sources.GetAsync(TenantId, id, cancellationToken) ?? throw new SftpSourceNotFoundException(id);

    private async Task<int> ImportedTodayAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        var startOfDay = new DateTimeOffset(_clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var (items, _) = await _activity.ListAsync(TenantId, sourceId, 1, TodayActivityScan, cancellationToken);
        return items.Count(a => a.Result == EmailActivityResult.Imported && a.OccurredOn >= startOfDay);
    }
}
