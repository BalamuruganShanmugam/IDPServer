using BoldIdp.Application.Abstractions;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.EmailIntake;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Commands and queries for email sources (S-009C §5). Tenant comes from <see cref="ITenantProvider"/> (ST-001).</summary>
public sealed class EmailSourceService
{
    private const int MaxActivityPageSize = 100;

    private readonly IEmailSourceRepository _sources;
    private readonly IEmailActivityRepository _activity;
    private readonly IMailboxAccess _access;
    private readonly MailboxConnectorResolver _connectors;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly ILogger<EmailSourceService> _logger;
    private readonly IEmailImportLedger _ledger;
    private readonly IMailboxConnectionStore _connections;
    private readonly ISecretResolver _secretResolver;
    private readonly bool _microsoftReadOnly;

    public EmailSourceService(
        IEmailSourceRepository sources,
        IEmailActivityRepository activity,
        IMailboxAccess access,
        MailboxConnectorResolver connectors,
        ITenantProvider tenant,
        TimeProvider clock,
        ILogger<EmailSourceService> logger,
        IOptions<EmailIntakeOptions> options,
        IEmailImportLedger ledger,
        IMailboxConnectionStore connections,
        ISecretResolver secretResolver)
    {
        _connections = connections;
        _secretResolver = secretResolver;
        _microsoftReadOnly = options.Value.OAuth.Microsoft.ReadOnly;
        _ledger = ledger;
        _sources = sources;
        _activity = activity;
        _access = access;
        _connectors = connectors;
        _tenant = tenant;
        _clock = clock;
        _logger = logger;
    }

    private Guid TenantId => _tenant.GetTenantId();

    public async Task<IReadOnlyList<EmailSourceDto>> ListAsync(CancellationToken cancellationToken = default) =>
        (await _sources.ListAsync(TenantId, cancellationToken)).OrderBy(s => s.CreatedOn).Select(EmailSourceDto.From).ToArray();

    public async Task<EmailSourceDto> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        EmailSourceDto.From(await RequireAsync(id, cancellationToken));

    public async Task<EmailSourceDto> CreateAsync(EmailSourceRequest request, CancellationToken cancellationToken = default)
    {
        var settings = ToSettings(request);
        settings = settings.Type == EmailSourceType.Imap
            ? await WithImapPasswordAsync(request, settings, null, cancellationToken)
            : await WithSignedInAccountAsync(settings, cancellationToken);
        EnforceReadOnly(settings);
        var source = EmailSource.Create(TenantId, settings, _clock.GetUtcNow());
        if (settings.Type == EmailSourceType.Imap && !request.RunImmediately)
        {
            source.RecordCheck(_clock.GetUtcNow());
        }

        await _sources.SaveAsync(source, cancellationToken);
        _logger.LogInformation("Email source {SourceId} ({Type}) created.", source.Id, source.Type);
        return EmailSourceDto.From(source);
    }

    public async Task<EmailSourceDto> UpdateAsync(Guid id, EmailSourceRequest request, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        var settings = ToSettings(request);
        if (settings.Type != source.Type)
        {
            throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("type", "The type of an existing source cannot change. Add a new source instead.") });
        }

        if (settings.Type == EmailSourceType.Imap)
        {
            settings = await WithImapPasswordAsync(request, settings, source, cancellationToken);
        }
        else
        {
            // Live mode: no new connection means "keep the current sign-in".
            if (_access.Mode == EmailIntakeOptions.LiveMode && settings.ConnectionId is null)
            {
                settings = settings with { ConnectionId = source.ConnectionId, Account = source.Account };
            }

            var signInChanged = settings.ConnectionId != source.ConnectionId || !string.Equals(settings.Account.Trim(), source.Account, StringComparison.OrdinalIgnoreCase);
            if (signInChanged)
            {
                settings = await WithSignedInAccountAsync(settings, cancellationToken);
            }
        }

        EnforceReadOnly(settings);
        var previousConnection = source.ConnectionId;
        source.Update(settings, _clock.GetUtcNow());
        if (settings.Type == EmailSourceType.Imap && request.RunImmediately)
        {
            source.PollNow(_clock.GetUtcNow());
        }

        await _sources.SaveAsync(source, cancellationToken);
        if (previousConnection is not null && previousConnection != source.ConnectionId)
        {
            await _access.ReleaseAsync(TenantId, previousConnection, cancellationToken);
        }

        return EmailSourceDto.From(source);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        if (!await _sources.DeleteAsync(TenantId, id, cancellationToken))
        {
            throw new EmailSourceNotFoundException(id);
        }

        await _access.ReleaseAsync(TenantId, source.ConnectionId, cancellationToken);
        await _ledger.ForgetSourceAsync(id, cancellationToken);
        _logger.LogInformation("Email source {SourceId} deleted and its sign-in removed.", id);
    }

    public Task<EmailSourceDto> PauseAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, s => s.Pause(_clock.GetUtcNow()), cancellationToken);

    public Task<EmailSourceDto> ResumeAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, s => s.Resume(_clock.GetUtcNow()), cancellationToken);

    public Task<EmailSourceDto> PollNowAsync(Guid id, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, s => s.PollNow(_clock.GetUtcNow()), cancellationToken);

    /// <summary>Sign in again. Live mode passes the new connection from the popup; fake mode passes the account.</summary>
    public async Task<EmailSourceDto> ReconnectAsync(Guid id, string? account, Guid? connectionId, CancellationToken cancellationToken = default)
    {
        var source = await RequireAsync(id, cancellationToken);
        MailboxCredential credential;
        try
        {
            credential = await _access.ResolveAsync(TenantId, source.Type, string.IsNullOrWhiteSpace(account) ? source.Account : account, connectionId, cancellationToken);
        }
        catch (MailboxAuthenticationException ex)
        {
            throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("account", ex.Message) });
        }

        var previousConnection = source.ConnectionId;
        source.Reconnect(credential.Account, connectionId, _clock.GetUtcNow());
        await _sources.SaveAsync(source, cancellationToken);
        if (previousConnection is not null && previousConnection != connectionId)
        {
            await _access.ReleaseAsync(TenantId, previousConnection, cancellationToken);
        }

        return EmailSourceDto.From(source);
    }

    /// <summary>Checks sign-in, mailbox access, the watched folder and the target folders. Missing target folders are created.</summary>
    public async Task<EmailConnectionTestResultDto> TestAsync(EmailSourceRequest request, CancellationToken cancellationToken = default)
    {
        var checks = new List<EmailConnectionCheckDto>();
        var type = ParseType(request.Type);
        if (type == EmailSourceType.Imap)
        {
            return await TestImapAsync(request, cancellationToken);
        }

        if (type is null || (string.IsNullOrWhiteSpace(request.Account) && request.ConnectionId is null))
        {
            checks.Add(new EmailConnectionCheckDto("Authentication", false, "Sign in first."));
            return new EmailConnectionTestResultDto(false, checks, _access.Mode);
        }

        var connector = _connectors.Get(type.Value);
        MailboxCredential credential;
        try
        {
            credential = await _access.ResolveAsync(TenantId, type.Value, request.Account, request.ConnectionId, cancellationToken);
            checks.Add(new EmailConnectionCheckDto("Authentication", true, credential.Account));
        }
        catch (Exception ex) when (ex is MailboxAuthenticationException or MailboxTransientException)
        {
            checks.Add(new EmailConnectionCheckDto("Authentication", false, ex.Message));
            return new EmailConnectionTestResultDto(false, checks, _access.Mode);
        }

        var mailbox = type == EmailSourceType.Microsoft365 && !string.IsNullOrWhiteSpace(request.MailboxAddress) ? request.MailboxAddress.Trim() : credential.Account;
        IReadOnlyList<string> folders;
        try
        {
            folders = await connector.ListFoldersAsync(credential, mailbox, cancellationToken);
            checks.Add(new EmailConnectionCheckDto("Mailbox access", true, mailbox));
        }
        catch (Exception ex) when (ex is MailboxAccessException or MailboxAuthenticationException or MailboxTransientException)
        {
            checks.Add(new EmailConnectionCheckDto("Mailbox access", false, ex.Message));
            return new EmailConnectionTestResultDto(false, checks, _access.Mode);
        }

        var watched = string.IsNullOrWhiteSpace(request.Folder) ? "Inbox" : request.Folder.Trim();
        var hasWatched = folders.Contains(watched, StringComparer.OrdinalIgnoreCase);
        checks.Add(new EmailConnectionCheckDto(type == EmailSourceType.Gmail ? "Label to watch" : "Folder to watch", hasWatched, hasWatched ? watched : $"'{watched}' was not found."));

        var action = ParseAction(request.AfterImport);
        if (action == AfterImportAction.LeaveInMailbox)
        {
            // Read-only access: nothing is created or moved in the mailbox.
            checks.Add(new EmailConnectionCheckDto("After import", true, "Read-only access: emails stay in the mailbox."));
            return new EmailConnectionTestResultDto(checks.All(c => c.Passed), checks, _access.Mode);
        }

        var targets = new List<string>();
        if (action is { } a && EmailIntakeRules.RequiresImportedFolder(a) && !string.IsNullOrWhiteSpace(request.ImportedFolder)) targets.Add(request.ImportedFolder.Trim());
        var failed = string.IsNullOrWhiteSpace(request.FailedFolder) ? EmailIntakeRules.DefaultFailedFolder(type.Value) : request.FailedFolder.Trim();
        targets.Add(failed);
        foreach (var target in targets.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = string.Equals(target, failed, StringComparison.OrdinalIgnoreCase) ? (type == EmailSourceType.Gmail ? "Failure label" : "Failure folder") : "Imported folder";
            try
            {
                var existed = folders.Contains(target, StringComparer.OrdinalIgnoreCase);
                await connector.EnsureFolderAsync(credential, mailbox, target, cancellationToken);
                checks.Add(new EmailConnectionCheckDto(name, true, existed ? target : $"{target} (created)"));
            }
            catch (Exception ex) when (ex is MailboxAccessException or MailboxAuthenticationException or MailboxTransientException)
            {
                checks.Add(new EmailConnectionCheckDto(name, false, ex.Message));
            }
        }

        return new EmailConnectionTestResultDto(checks.All(c => c.Passed), checks, _access.Mode);
    }

    /// <summary>
    /// Generic IMAP test: server reachable over SSL/TLS, sign-in, mailbox access, the watched folder and the target folders.
    /// The password must be sent with the request; the saved one is never used so it cannot be tried against another server.
    /// </summary>
    private async Task<EmailConnectionTestResultDto> TestImapAsync(EmailSourceRequest request, CancellationToken cancellationToken)
    {
        var checks = new List<EmailConnectionCheckDto>();
        EmailConnectionTestResultDto Done() => new(checks.All(c => c.Passed), checks, _access.Mode);

        var host = (request.ImapHost ?? string.Empty).Trim();
        var username = (request.Account ?? string.Empty).Trim();
        if (!EmailIntakeRules.IsValidImapHost(host) || request.ImapPort is < 1 or > 65535)
        {
            checks.Add(new EmailConnectionCheckDto("Server", false, "Enter a valid IMAP server and port."));
            return Done();
        }

        if (username.Length == 0 || string.IsNullOrEmpty(request.Password))
        {
            checks.Add(new EmailConnectionCheckDto("Authentication", false, "Enter the username and password to test the connection."));
            return Done();
        }

        var resolvedPassword = await SftpSourceService.ResolvePasswordAsync(_secretResolver, TenantId, request.Password, cancellationToken);
        var connector = _connectors.Get(EmailSourceType.Imap);
        var credential = new MailboxCredential(username, resolvedPassword!, host, request.ImapPort);
        IReadOnlyList<string> folders;
        try
        {
            folders = await connector.ListFoldersAsync(credential, username, cancellationToken);
            checks.Add(new EmailConnectionCheckDto("Server", true, $"{host}:{request.ImapPort} (SSL/TLS)"));
            checks.Add(new EmailConnectionCheckDto("Authentication", true, "Authentication successful."));
            checks.Add(new EmailConnectionCheckDto("Mailbox access", true, "Mailbox accessible."));
        }
        catch (MailboxTransientException ex)
        {
            checks.Add(new EmailConnectionCheckDto("Server", false, ex.Message));
            return Done();
        }
        catch (MailboxAuthenticationException ex)
        {
            checks.Add(new EmailConnectionCheckDto("Server", true, $"{host}:{request.ImapPort} (SSL/TLS)"));
            checks.Add(new EmailConnectionCheckDto("Authentication", false, ex.Message));
            return Done();
        }
        catch (MailboxAccessException ex)
        {
            checks.Add(new EmailConnectionCheckDto("Mailbox access", false, ex.Message));
            return Done();
        }

        var watched = string.IsNullOrWhiteSpace(request.Folder) ? "Inbox" : request.Folder.Trim();
        var hasWatched = folders.Contains(watched, StringComparer.OrdinalIgnoreCase);
        checks.Add(new EmailConnectionCheckDto("Folder to watch", hasWatched, hasWatched ? watched : $"'{watched}' was not found."));

        var action = ParseAction(request.AfterImport);
        var targets = new List<string>();
        if (action is { } a && EmailIntakeRules.RequiresImportedFolder(a) && !string.IsNullOrWhiteSpace(request.ImportedFolder)) targets.Add(request.ImportedFolder.Trim());
        var failed = string.IsNullOrWhiteSpace(request.FailedFolder) ? EmailIntakeRules.DefaultFailedFolder(EmailSourceType.Imap) : request.FailedFolder.Trim();
        targets.Add(failed);
        foreach (var target in targets.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = string.Equals(target, failed, StringComparison.OrdinalIgnoreCase) ? "Failure folder" : "Imported folder";
            try
            {
                var existed = folders.Contains(target, StringComparer.OrdinalIgnoreCase);
                await connector.EnsureFolderAsync(credential, username, target, cancellationToken);
                checks.Add(new EmailConnectionCheckDto(name, true, existed ? target : $"{target} (created)"));
            }
            catch (Exception ex) when (ex is MailboxAccessException or MailboxAuthenticationException or MailboxTransientException)
            {
                checks.Add(new EmailConnectionCheckDto(name, false, ex.Message));
            }
        }

        return Done();
    }

    /// <summary>
    /// Stores the generic IMAP password in the connection store (encrypted at rest) and links it to the source. A blank password keeps
    /// the saved one only while the username and server are unchanged, so a saved password is never sent to a different server.
    /// </summary>
    private async Task<EmailSourceSettings> WithImapPasswordAsync(EmailSourceRequest request, EmailSourceSettings settings, EmailSource? existing, CancellationToken cancellationToken)
    {
        EmailSource.Validate(settings with { ConnectionId = existing?.ConnectionId ?? Guid.Empty });

        if (string.IsNullOrEmpty(request.Password))
        {
            var unchanged = existing?.ConnectionId is not null
                && string.Equals(existing.Account, settings.Account.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.ImapHost, settings.ImapHost?.Trim(), StringComparison.OrdinalIgnoreCase)
                && existing.ImapPort == settings.ImapPort;
            if (!unchanged)
            {
                throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("password", "Enter the password.") });
            }

            return settings with { ConnectionId = existing!.ConnectionId };
        }

        var connection = new MailboxConnection(Guid.NewGuid(), TenantId, EmailSourceType.Imap, settings.Account.Trim(), request.Password, "imap", _clock.GetUtcNow(), null);
        await _connections.SaveAsync(connection, cancellationToken);
        return settings with { ConnectionId = connection.Id };
    }

    public async Task<IReadOnlyList<string>> ListFoldersAsync(string type, string? account, Guid? connectionId, string? mailbox, CancellationToken cancellationToken = default)
    {
        var parsed = ParseType(type) ?? throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("type", "Choose Microsoft 365, Gmail or IMAP.") });
        if (string.IsNullOrWhiteSpace(account) && connectionId is null)
        {
            throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("account", "Sign in first.") });
        }

        var credential = await _access.ResolveAsync(TenantId, parsed, account, connectionId, cancellationToken);
        var target = parsed == EmailSourceType.Microsoft365 && !string.IsNullOrWhiteSpace(mailbox) ? mailbox.Trim() : credential.Account;
        return await _connectors.Get(parsed).ListFoldersAsync(credential, target, cancellationToken);
    }

    public async Task<EmailActivityPageDto> ListActivityAsync(Guid? sourceId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxActivityPageSize);
        var (items, total) = await _activity.ListAsync(TenantId, sourceId, page, pageSize, cancellationToken);
        return new EmailActivityPageDto(items.Select(EmailActivityDto.Create).ToArray(), page, pageSize, total);
    }

    internal async Task<EmailSource> RequireAsync(Guid id, CancellationToken cancellationToken) =>
        await _sources.GetAsync(TenantId, id, cancellationToken) ?? throw new EmailSourceNotFoundException(id);

    private async Task<EmailSourceDto> ChangeAsync(Guid id, Action<EmailSource> change, CancellationToken cancellationToken)
    {
        var source = await RequireAsync(id, cancellationToken);
        change(source);
        await _sources.SaveAsync(source, cancellationToken);
        return EmailSourceDto.From(source);
    }

    /// <summary>
    /// Read-only testing mode (EmailIntake:OAuth:Microsoft:ReadOnly): Microsoft 365 sources must use "Leave in mailbox" and their own
    /// mailbox (no Mail.ReadWrite or shared-mailbox permission). "Leave in mailbox" is refused when the mode is off.
    /// </summary>
    private void EnforceReadOnly(EmailSourceSettings settings)
    {
        var errors = new List<EmailSourceValidationError>();
        var readOnly = _microsoftReadOnly && settings.Type == EmailSourceType.Microsoft365;
        if (readOnly && settings.AfterImport != AfterImportAction.LeaveInMailbox)
        {
            errors.Add(new EmailSourceValidationError("afterImport", "Microsoft 365 has read-only access on this server. Choose \"Leave in mailbox\"."));
        }
        else if (!readOnly && settings.AfterImport == AfterImportAction.LeaveInMailbox)
        {
            errors.Add(new EmailSourceValidationError("afterImport", "\"Leave in mailbox\" is available only when Microsoft 365 read-only access is turned on."));
        }

        if (readOnly && !string.IsNullOrWhiteSpace(settings.Account) && !string.IsNullOrWhiteSpace(settings.MailboxAddress)
            && !string.Equals(settings.MailboxAddress.Trim(), settings.Account.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new EmailSourceValidationError("mailboxAddress", "Read-only access covers your own mailbox only. Use the signed-in address."));
        }

        if (errors.Count > 0)
        {
            throw new EmailSourceValidationException(errors);
        }
    }

    /// <summary>Resolves the sign-in and takes the account from it, so a client can never claim another mailbox owner.</summary>
    private async Task<EmailSourceSettings> WithSignedInAccountAsync(EmailSourceSettings settings, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(settings.Account) && settings.ConnectionId is null)
        {
            return settings; // the aggregate reports "Sign in first."
        }

        try
        {
            var credential = await _access.ResolveAsync(TenantId, settings.Type, settings.Account, settings.ConnectionId, cancellationToken);
            return settings with { Account = credential.Account };
        }
        catch (Exception ex) when (ex is MailboxAuthenticationException or MailboxTransientException)
        {
            throw new EmailSourceValidationException(new[] { new EmailSourceValidationError("account", ex.Message) });
        }
    }

    public static EmailSourceSettings ToSettings(EmailSourceRequest r)
    {
        var errors = new List<EmailSourceValidationError>();
        var type = ParseType(r.Type);
        if (type is null) errors.Add(new EmailSourceValidationError("type", "Choose Microsoft 365, Gmail or IMAP."));
        var resolvedType = type ?? EmailSourceType.Microsoft365;

        AfterImportAction action;
        if (string.IsNullOrWhiteSpace(r.AfterImport))
        {
            action = EmailIntakeRules.AllowedActions(resolvedType, r.OnlyUnread)[0];
        }
        else if (ParseAction(r.AfterImport) is { } parsed)
        {
            action = parsed;
        }
        else
        {
            errors.Add(new EmailSourceValidationError("afterImport", "Choose an after-import action."));
            action = EmailIntakeRules.AllowedActions(resolvedType, r.OnlyUnread)[0];
        }

        if (errors.Count > 0)
        {
            throw new EmailSourceValidationException(errors);
        }

        return new EmailSourceSettings(
            r.Name ?? string.Empty,
            resolvedType,
            r.Account ?? string.Empty,
            r.MailboxAddress,
            string.IsNullOrWhiteSpace(r.Folder) ? "Inbox" : r.Folder,
            EmailIntakeRules.ParseSenders(r.AllowedSenders),
            r.SubjectContains,
            r.OnlyUnread,
            r.IgnoreInlineImages,
            action,
            r.ImportedFolder,
            r.FailedFolder ?? string.Empty,
            r.MaxRetries,
            r.PollIntervalMinutes,
            r.Enabled,
            r.ConnectionId,
            r.ImapHost,
            r.ImapPort);
    }

    private static EmailSourceType? ParseType(string? value) =>
        Enum.TryParse<EmailSourceType>(value, ignoreCase: true, out var type) && Enum.IsDefined(type) ? type : null;

    private static AfterImportAction? ParseAction(string? value) =>
        Enum.TryParse<AfterImportAction>(value, ignoreCase: true, out var action) && Enum.IsDefined(action) ? action : null;
}
