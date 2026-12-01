using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.EmailIntake;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Services;
using Google.Apis.Util;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// Reads a Google Workspace mailbox with the Gmail API. Signs in as a service account with
/// domain-wide delegation (scope gmail.modify) and acts as the mailbox user. Gmail has labels
/// instead of folders: "move" adds the target label and removes the label being read.
/// </summary>
public sealed class GmailMailboxReader : IMailboxReader
{
    private const string Me = "me";
    private const string ApplicationName = "Bold IDP";
    private const int MaxCachedMessages = 500;

    private readonly ConcurrentDictionary<string, GmailService> _services = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _labelIdsByName = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GmailMessageData> _messages = new(StringComparer.Ordinal);
    private readonly ILogger<GmailMailboxReader> _logger;

    public GmailMailboxReader(ILogger<GmailMailboxReader> logger)
    {
        _logger = logger;
    }

    public async Task<MailboxTestResult> TestAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var checks = new List<MailboxTestCheck>();

        var errors = config.ValidateConnection(credentialPath);
        if (errors.Count > 0)
        {
            checks.Add(new MailboxTestCheck("Settings", false, string.Join(" ", errors)));
            return new MailboxTestResult(false, "FailedUnknown", "Fix the settings and test again.", checks, null);
        }

        var variable = config.ResolveSecretVariable(credentialPath);
        var json = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(json))
        {
            checks.Add(new MailboxTestCheck("Service account key", false, $"Environment variable '{variable}' is not set on the API server."));
            return new MailboxTestResult(false, "FailedAuth", "The service account key is not available on the server.", checks, null);
        }

        var clientId = GmailMessageParser.ReadServiceAccountClientId(json);
        if (clientId is null)
        {
            checks.Add(new MailboxTestCheck("Service account key", false, $"'{variable}' does not hold a service account JSON key (type \"service_account\")."));
            return new MailboxTestResult(false, "FailedAuth", "The service account key is not valid.", checks, null);
        }

        checks.Add(new MailboxTestCheck("Service account key", true, $"Found in '{variable}' (client ID {clientId})."));

        try
        {
            var service = GetService(config, credentialPath);
            var readLabel = await service.Users.Labels.Get(Me, config.EffectiveFolderId).ExecuteAsync(cancellationToken);
            checks.Add(new MailboxTestCheck("Signed in to Gmail", true, $"Acting as {config.Mailbox} through domain-wide delegation."));
            checks.Add(new MailboxTestCheck(
                "Label to read",
                true,
                $"{readLabel.Name ?? config.EffectiveFolderId} ({readLabel.MessagesUnread ?? 0} unread, {readLabel.MessagesTotal ?? 0} total)."));

            var receivedAfter = config.ResolveReceivedAfter(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var messages = await ListMessagesAsync(config, credentialPath, receivedAfter, EmailSourceConfig.MaxEmailsPerRunLimit, cancellationToken);
            var matching = messages.Count(message => EmailIntakeFilter.EvaluateEmail(config, message) == EmailDecision.Accept);
            checks.Add(new MailboxTestCheck(
                "Emails to import",
                true,
                config.StartFrom == MailStartFrom.NewOnly
                    ? "Only emails that arrive after the source is turned on will be imported."
                    : $"{messages.Count} email(s) with attachments in range, {matching} match the filters."));

            await AddLabelCheckAsync(service, "Imported label", config.ImportedFolderId, config.ImportedFolderName, checks, cancellationToken);
            await AddLabelCheckAsync(service, "Failed label", config.FailedFolderId, config.FailedFolderName, checks, cancellationToken);

            return new MailboxTestResult(
                true,
                "Success",
                "Connection works. Labelling emails needs the gmail.modify scope, which is checked on the first run.",
                checks,
                config.StartFrom == MailStartFrom.NewOnly ? 0 : matching);
        }
        catch (TokenResponseException ex)
        {
            _logger.LogWarning(ex, "Gmail sign-in failed for mailbox {Mailbox}.", config.Mailbox);
            var detail = string.Equals(ex.Error?.Error, "unauthorized_client", StringComparison.OrdinalIgnoreCase)
                ? $"Domain-wide delegation is not authorised for client ID {clientId}. In the Google Admin console, add this client ID with scope https://www.googleapis.com/auth/gmail.modify, then test again. New delegations can take a while to apply."
                : $"Google rejected the sign-in ({ex.Error?.Error ?? "unknown error"}). Check the key and that {config.Mailbox} is a user in your Google Workspace domain.";
            checks.Add(new MailboxTestCheck("Signed in to Gmail", false, detail));
            return new MailboxTestResult(false, "FailedAuth", "Google sign-in failed.", checks, null);
        }
        catch (GoogleApiException ex)
        {
            var (result, detail) = DescribeApiError(ex);
            _logger.LogWarning(ex, "Gmail test failed for {Mailbox}: {Detail}", config.Mailbox, detail);
            checks.Add(new MailboxTestCheck("Gmail API", false, detail));
            return new MailboxTestResult(false, result, detail, checks, null);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Could not reach Google.");
            checks.Add(new MailboxTestCheck("Network", false, "Could not reach gmail.googleapis.com or oauth2.googleapis.com from the API server."));
            return new MailboxTestResult(false, "FailedConnectivity", "Google is not reachable from the server.", checks, null);
        }
    }

    public async Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default)
    {
        var service = GetService(config, credentialPath);
        var response = await service.Users.Labels.List(Me).ExecuteAsync(cancellationToken);
        return GmailMessageParser.ToFolders((response.Labels ?? []).Select(label => (label.Id ?? string.Empty, label.Name ?? label.Id ?? string.Empty, label.Type ?? "user")));
    }

    public async Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(
        EmailSourceConfig config,
        string? credentialPath,
        DateTimeOffset receivedAfterUtc,
        int max,
        CancellationToken cancellationToken = default)
    {
        var service = GetService(config, credentialPath);
        var labelId = await ResolveLabelIdAsync(service, config, config.EffectiveFolderId, create: false, cancellationToken);

        var request = service.Users.Messages.List(Me);
        request.LabelIds = new Repeatable<string>([labelId]);
        request.Q = GmailMessageParser.BuildQuery(receivedAfterUtc, config.ReadMode == MailReadMode.UnreadOnly);
        request.MaxResults = Math.Clamp(max, 1, EmailSourceConfig.MaxEmailsPerRunLimit);
        var page = await request.ExecuteAsync(cancellationToken);

        var result = new List<MailboxMessage>();
        foreach (var reference in page.Messages ?? [])
        {
            if (string.IsNullOrWhiteSpace(reference.Id))
            {
                continue;
            }

            var data = await GetMessageAsync(service, config, reference.Id, cancellationToken);
            result.Add(GmailMessageParser.ToMailboxMessage(data));
        }

        // Gmail lists newest first; the intake works oldest first.
        return result.OrderBy(message => message.ReceivedAtUtc).ToArray();
    }

    public async Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(
        EmailSourceConfig config,
        string? credentialPath,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        var service = GetService(config, credentialPath);
        var cacheKey = MessageKey(config, messageId);
        var data = _messages.TryRemove(cacheKey, out var cached)
            ? cached
            : await FetchMessageAsync(service, messageId, cancellationToken);

        var result = new List<MailboxAttachment>();
        foreach (var reference in GmailMessageParser.FindAttachments(data.Payload))
        {
            byte[] content;
            if (!string.IsNullOrEmpty(reference.InlineData))
            {
                content = GmailMessageParser.DecodeBase64Url(reference.InlineData);
            }
            else
            {
                var body = await service.Users.Messages.Attachments.Get(Me, messageId, reference.AttachmentId).ExecuteAsync(cancellationToken);
                content = GmailMessageParser.DecodeBase64Url(body.Data);
            }

            result.Add(new MailboxAttachment(
                string.IsNullOrEmpty(reference.AttachmentId) ? reference.FileName : reference.AttachmentId,
                reference.FileName,
                reference.ContentType,
                reference.Size > 0 ? reference.Size : content.LongLength,
                reference.IsInline,
                content));
        }

        return result;
    }

    public Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        ModifyAsync(config, credentialPath, messageId, [], [GmailMessageParser.UnreadLabel], cancellationToken);

    public async Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default)
    {
        var service = GetService(config, credentialPath);
        var target = await ResolveLabelIdAsync(service, config, destinationFolderId, create: true, cancellationToken);
        var source = await ResolveLabelIdAsync(service, config, config.EffectiveFolderId, create: false, cancellationToken);
        var (add, remove) = GmailMessageParser.MoveChanges(source, target);
        await ModifyAsync(config, credentialPath, messageId, add, remove, cancellationToken);
    }

    public async Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default)
    {
        // Trash, not permanent delete: Gmail keeps it for 30 days and gmail.modify cannot delete permanently.
        await GetService(config, credentialPath).Users.Messages.Trash(Me, messageId).ExecuteAsync(cancellationToken);
    }

    private async Task ModifyAsync(
        EmailSourceConfig config,
        string? credentialPath,
        string messageId,
        IReadOnlyList<string> add,
        IReadOnlyList<string> remove,
        CancellationToken cancellationToken)
    {
        var body = new ModifyMessageRequest
        {
            AddLabelIds = add.Count > 0 ? add.ToList() : null,
            RemoveLabelIds = remove.Count > 0 ? remove.ToList() : null,
        };
        await GetService(config, credentialPath).Users.Messages.Modify(body, Me, messageId).ExecuteAsync(cancellationToken);
    }

    private async Task<GmailMessageData> GetMessageAsync(GmailService service, EmailSourceConfig config, string messageId, CancellationToken cancellationToken)
    {
        var data = await FetchMessageAsync(service, messageId, cancellationToken);

        // Keep the parsed message so GetAttachmentsAsync does not fetch it again (60 quota units each).
        if (_messages.Count >= MaxCachedMessages)
        {
            _messages.Clear();
        }

        _messages[MessageKey(config, messageId)] = data;
        return data;
    }

    private static async Task<GmailMessageData> FetchMessageAsync(GmailService service, string messageId, CancellationToken cancellationToken)
    {
        var request = service.Users.Messages.Get(Me, messageId);
        request.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Full;
        var message = await request.ExecuteAsync(cancellationToken);

        return new GmailMessageData(
            message.Id ?? messageId,
            (message.LabelIds ?? []).ToArray(),
            message.InternalDate,
            message.Payload is null ? null : ToPart(message.Payload));
    }

    private static GmailPart ToPart(MessagePart part)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in part.Headers ?? [])
        {
            if (!string.IsNullOrEmpty(header.Name) && !headers.ContainsKey(header.Name))
            {
                headers[header.Name] = header.Value ?? string.Empty;
            }
        }

        return new GmailPart(
            part.MimeType,
            part.Filename,
            headers,
            part.Body?.AttachmentId,
            part.Body?.Size ?? 0,
            part.Body?.Data,
            (part.Parts ?? []).Select(ToPart).ToArray());
    }

    /// <summary>
    /// Returns the label id to use. A "new:Name" id is looked up by name and, when <paramref name="create"/> is true, created if missing.
    /// </summary>
    private async Task<string> ResolveLabelIdAsync(GmailService service, EmailSourceConfig config, string folderId, bool create, CancellationToken cancellationToken)
    {
        if (!EmailSourceConfig.IsNewLabel(folderId))
        {
            return folderId;
        }

        var name = folderId[EmailSourceConfig.NewLabelPrefix.Length..].Trim();
        var cacheKey = $"{config.Mailbox.Trim().ToLowerInvariant()}|{name}";
        if (_labelIdsByName.TryGetValue(cacheKey, out var cachedId))
        {
            return cachedId;
        }

        var labels = await service.Users.Labels.List(Me).ExecuteAsync(cancellationToken);
        var existing = (labels.Labels ?? []).FirstOrDefault(label => string.Equals(label.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing?.Id is { } id)
        {
            _labelIdsByName[cacheKey] = id;
            return id;
        }

        if (!create)
        {
            throw new InvalidOperationException($"Gmail label '{name}' does not exist yet.");
        }

        var created = await service.Users.Labels.Create(
            new Label { Name = name, LabelListVisibility = "labelShow", MessageListVisibility = "show" },
            Me).ExecuteAsync(cancellationToken);
        _logger.LogInformation("Created Gmail label {Label} in mailbox {Mailbox}.", name, config.Mailbox);

        var createdId = created.Id ?? throw new InvalidOperationException($"Gmail did not return an id for label '{name}'.");
        _labelIdsByName[cacheKey] = createdId;
        return createdId;
    }

    private async Task AddLabelCheckAsync(GmailService service, string name, string folderId, string folderName, List<MailboxTestCheck> checks, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(folderId))
        {
            return;
        }

        if (EmailSourceConfig.IsNewLabel(folderId))
        {
            var labelName = folderId[EmailSourceConfig.NewLabelPrefix.Length..].Trim();
            var labels = await service.Users.Labels.List(Me).ExecuteAsync(cancellationToken);
            var exists = (labels.Labels ?? []).Any(label => string.Equals(label.Name, labelName, StringComparison.OrdinalIgnoreCase));
            checks.Add(new MailboxTestCheck(name, true, exists ? $"{labelName} exists." : $"{labelName} will be created on the first run."));
            return;
        }

        var label = await service.Users.Labels.Get(Me, folderId).ExecuteAsync(cancellationToken);
        checks.Add(new MailboxTestCheck(name, true, label.Name ?? folderName));
    }

    private GmailService GetService(EmailSourceConfig config, string? credentialPath)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = config.ValidateConnection(credentialPath);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        var variable = config.ResolveSecretVariable(credentialPath);
        var json = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException($"Environment variable '{variable}' is not set.");
        }

        if (GmailMessageParser.ReadServiceAccountClientId(json) is null)
        {
            throw new InvalidOperationException($"Environment variable '{variable}' does not hold a service account JSON key.");
        }

        var mailbox = config.Mailbox.Trim();
        var key = $"{Hash(json)}|{mailbox.ToLowerInvariant()}";
        return _services.GetOrAdd(key, _ =>
        {
            // CredentialFactory with an explicit type only accepts a service account key, never other credential configs.
            var credential = CredentialFactory.FromJson(json, "service_account")
                .CreateScoped(GmailService.Scope.GmailModify)
                .CreateWithUser(mailbox);

            return new GmailService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = ApplicationName,
            });
        });
    }

    private static string MessageKey(EmailSourceConfig config, string messageId) => $"{config.Mailbox.Trim().ToLowerInvariant()}|{messageId}";

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static (string Result, string Detail) DescribeApiError(GoogleApiException error) => error.HttpStatusCode switch
    {
        HttpStatusCode.Unauthorized => ("FailedAuth", "Google rejected the credentials. Check the service account key and the domain-wide delegation."),
        HttpStatusCode.Forbidden => ("FailedPermission", "Access denied. Check that the Gmail API is enabled in the Cloud project and that the delegation includes the gmail.modify scope."),
        HttpStatusCode.NotFound => ("FailedPermission", "Label or mailbox not found. Choose the label again."),
        HttpStatusCode.BadRequest when error.Message.Contains("failedPrecondition", StringComparison.OrdinalIgnoreCase)
            => ("FailedPermission", "Gmail is not enabled for this user, or the mailbox is not in your Google Workspace domain."),
        _ => ("FailedUnknown", error.Message),
    };
}
