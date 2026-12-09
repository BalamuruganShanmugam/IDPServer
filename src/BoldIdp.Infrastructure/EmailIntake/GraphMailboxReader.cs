using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Azure.Identity;
using BoldIdp.Application.EmailIntake;
using Microsoft.Extensions.Logging;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using MovePostRequestBody = Microsoft.Graph.Users.Item.Messages.Item.Move.MovePostRequestBody;
// Microsoft.Graph 5.105 added its own Models.MailboxFolder; this file means the Bold IDP one (IMailboxReader's folder list).
using MailboxFolder = BoldIdp.Application.EmailIntake.MailboxFolder;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// Reads a Microsoft 365 mailbox with Microsoft Graph using app-only (client credential) sign-in,
/// the same way <see cref="OneDriveService"/> does. Needs the Mail.ReadWrite application permission
/// with admin consent; an Exchange application access policy should limit it to the intake mailbox.
/// </summary>
public sealed class GraphMailboxReader : IMailboxReader
{
    private static readonly string[] Scopes = ["https://graph.microsoft.com/.default"];
    private static readonly string[] MessageFields = ["id", "internetMessageId", "subject", "from", "receivedDateTime", "isRead", "hasAttachments"];

    private readonly ConcurrentDictionary<string, GraphServiceClient> _clients = new(StringComparer.Ordinal);
    private readonly ILogger<GraphMailboxReader> _logger;

    public GraphMailboxReader(ILogger<GraphMailboxReader> logger)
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

        var secretVariable = config.ResolveSecretVariable(credentialPath);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(secretVariable)))
        {
            checks.Add(new MailboxTestCheck("Client secret", false, $"Environment variable '{secretVariable}' is not set on the API server."));
            return new MailboxTestResult(false, "FailedAuth", "The client secret is not available on the server.", checks, null);
        }

        checks.Add(new MailboxTestCheck("Client secret", true, $"Found in '{secretVariable}'."));

        try
        {
            var client = GetClient(config, credentialPath);
            var mailbox = client.Users[config.Mailbox.Trim()];

            var folder = await mailbox.MailFolders[config.EffectiveFolderId].GetAsync(cancellationToken: cancellationToken);
            checks.Add(new MailboxTestCheck("Signed in to Microsoft Graph", true, "App-only sign-in succeeded."));
            checks.Add(new MailboxTestCheck(
                "Mailbox and folder",
                true,
                $"{config.Mailbox} · {folder?.DisplayName ?? config.FolderName} ({folder?.UnreadItemCount ?? 0} unread, {folder?.TotalItemCount ?? 0} total)."));

            var receivedAfter = config.ResolveReceivedAfter(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var messages = await ListMessagesAsync(config, credentialPath, receivedAfter, EmailSourceConfig.MaxEmailsPerRunLimit, cancellationToken);
            var matching = messages.Count(message => EmailIntakeFilter.EvaluateEmail(config, message) == EmailDecision.Accept);
            checks.Add(new MailboxTestCheck(
                "Emails to import",
                true,
                config.StartFrom == MailStartFrom.NewOnly
                    ? "Only emails that arrive after the source is turned on will be imported."
                    : $"{messages.Count} email(s) with attachments in range, {matching} match the filters."));

            if (!string.IsNullOrWhiteSpace(config.ImportedFolderId))
            {
                var imported = await mailbox.MailFolders[config.ImportedFolderId].GetAsync(cancellationToken: cancellationToken);
                checks.Add(new MailboxTestCheck("Imported folder", true, imported?.DisplayName ?? config.ImportedFolderName));
            }

            if (!string.IsNullOrWhiteSpace(config.FailedFolderId))
            {
                var failed = await mailbox.MailFolders[config.FailedFolderId].GetAsync(cancellationToken: cancellationToken);
                checks.Add(new MailboxTestCheck("Failed folder", true, failed?.DisplayName ?? config.FailedFolderName));
            }

            return new MailboxTestResult(
                true,
                "Success",
                "Connection works. Moving and marking emails needs the Mail.ReadWrite permission, which is checked on the first run.",
                checks,
                config.StartFrom == MailStartFrom.NewOnly ? 0 : matching);
        }
        catch (AuthenticationFailedException ex)
        {
            _logger.LogWarning(ex, "Graph sign-in failed for mailbox {Mailbox}.", config.Mailbox);
            checks.Add(new MailboxTestCheck("Signed in to Microsoft Graph", false, "Sign-in failed. Check the tenant ID, client ID and secret."));
            return new MailboxTestResult(false, "FailedAuth", "Microsoft sign-in failed.", checks, null);
        }
        catch (ODataError ex)
        {
            var (result, detail) = DescribeGraphError(ex);
            _logger.LogWarning(ex, "Graph mailbox test failed for {Mailbox}: {Detail}", config.Mailbox, detail);
            checks.Add(new MailboxTestCheck("Mailbox and folder", false, detail));
            return new MailboxTestResult(false, result, detail, checks, null);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Could not reach Microsoft Graph.");
            checks.Add(new MailboxTestCheck("Network", false, "Could not reach graph.microsoft.com or login.microsoftonline.com from the API server."));
            return new MailboxTestResult(false, "FailedConnectivity", "Microsoft Graph is not reachable from the server.", checks, null);
        }
    }

    public async Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default)
    {
        var mailbox = GetClient(config, credentialPath).Users[config.Mailbox.Trim()];
        var result = new List<MailboxFolder>();

        var topLevel = await mailbox.MailFolders.GetAsync(request => request.QueryParameters.Top = 100, cancellationToken);
        foreach (var folder in topLevel?.Value ?? [])
        {
            if (string.IsNullOrWhiteSpace(folder.Id))
            {
                continue;
            }

            var name = folder.DisplayName ?? folder.Id;
            result.Add(new MailboxFolder(folder.Id, name, name, folder.UnreadItemCount ?? 0, folder.TotalItemCount ?? 0));

            if ((folder.ChildFolderCount ?? 0) == 0)
            {
                continue;
            }

            var children = await mailbox.MailFolders[folder.Id].ChildFolders.GetAsync(request => request.QueryParameters.Top = 100, cancellationToken);
            foreach (var child in children?.Value ?? [])
            {
                if (string.IsNullOrWhiteSpace(child.Id))
                {
                    continue;
                }

                var childName = child.DisplayName ?? child.Id;
                result.Add(new MailboxFolder(child.Id, childName, $"{name} / {childName}", child.UnreadItemCount ?? 0, child.TotalItemCount ?? 0));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(
        EmailSourceConfig config,
        string? credentialPath,
        DateTimeOffset receivedAfterUtc,
        int max,
        CancellationToken cancellationToken = default)
    {
        var mailbox = GetClient(config, credentialPath).Users[config.Mailbox.Trim()];

        // Graph requires the $orderby property to appear first in $filter.
        var filter = $"receivedDateTime ge {receivedAfterUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)} and hasAttachments eq true";
        if (config.ReadMode == MailReadMode.UnreadOnly)
        {
            filter += " and isRead eq false";
        }

        var page = await mailbox.MailFolders[config.EffectiveFolderId].Messages.GetAsync(request =>
        {
            request.QueryParameters.Filter = filter;
            request.QueryParameters.Orderby = ["receivedDateTime asc"];
            request.QueryParameters.Top = Math.Clamp(max, 1, EmailSourceConfig.MaxEmailsPerRunLimit);
            request.QueryParameters.Select = MessageFields;
        }, cancellationToken);

        return (page?.Value ?? [])
            .Where(message => !string.IsNullOrWhiteSpace(message.Id))
            .Select(message => new MailboxMessage(
                message.Id!,
                message.InternetMessageId,
                message.Subject ?? string.Empty,
                message.From?.EmailAddress?.Address ?? string.Empty,
                message.ReceivedDateTime ?? DateTimeOffset.MinValue,
                message.IsRead ?? false,
                message.HasAttachments ?? false))
            .ToArray();
    }

    public async Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(
        EmailSourceConfig config,
        string? credentialPath,
        string messageId,
        CancellationToken cancellationToken = default)
    {
        var message = GetClient(config, credentialPath).Users[config.Mailbox.Trim()].Messages[messageId];
        var page = await message.Attachments.GetAsync(cancellationToken: cancellationToken);
        var result = new List<MailboxAttachment>();

        foreach (var attachment in page?.Value ?? [])
        {
            // Item attachments (attached emails) and reference attachments (cloud links) are not files.
            if (attachment is not FileAttachment file || string.IsNullOrWhiteSpace(file.Id))
            {
                continue;
            }

            var bytes = file.ContentBytes;
            if (bytes is null || bytes.Length == 0)
            {
                // Large attachments can come back without content in the list; fetch them one by one.
                var single = await message.Attachments[file.Id].GetAsync(cancellationToken: cancellationToken) as FileAttachment;
                bytes = single?.ContentBytes ?? [];
            }

            result.Add(new MailboxAttachment(
                file.Id,
                Path.GetFileName(file.Name ?? "attachment"),
                file.ContentType ?? "application/octet-stream",
                file.Size is > 0 ? file.Size.Value : bytes.LongLength,
                file.IsInline ?? false,
                bytes));
        }

        return result;
    }

    public Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        GetClient(config, credentialPath).Users[config.Mailbox.Trim()].Messages[messageId]
            .PatchAsync(new Message { IsRead = true }, cancellationToken: cancellationToken);

    public Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default) =>
        GetClient(config, credentialPath).Users[config.Mailbox.Trim()].Messages[messageId].Move
            .PostAsync(new MovePostRequestBody { DestinationId = destinationFolderId }, cancellationToken: cancellationToken);

    public Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        GetClient(config, credentialPath).Users[config.Mailbox.Trim()].Messages[messageId]
            .DeleteAsync(cancellationToken: cancellationToken);

    private GraphServiceClient GetClient(EmailSourceConfig config, string? credentialPath)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = config.ValidateConnection(credentialPath);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        var secretVariable = config.ResolveSecretVariable(credentialPath);
        var secret = Environment.GetEnvironmentVariable(secretVariable);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException($"Environment variable '{secretVariable}' is not set.");
        }

        // Cache one client per app registration and secret so tokens are reused between calls.
        var key = $"{config.DirectoryTenantId.Trim()}|{config.ClientId.Trim()}|{Hash(secret)}";
        return _clients.GetOrAdd(key, _ =>
            new GraphServiceClient(new ClientSecretCredential(config.DirectoryTenantId.Trim(), config.ClientId.Trim(), secret), Scopes));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static (string Result, string Detail) DescribeGraphError(ODataError error)
    {
        var code = error.Error?.Code ?? string.Empty;
        var message = error.Error?.Message ?? error.Message;

        return error.ResponseStatusCode switch
        {
            401 => ("FailedAuth", "Microsoft Graph rejected the sign-in. Check the tenant ID, client ID and secret."),
            403 => ("FailedPermission", "The app has no access to this mailbox. Grant Mail.ReadWrite (application) with admin consent and check any application access policy."),
            404 => ("FailedPermission", $"Mailbox or folder not found ({code})."),
            _ => ("FailedUnknown", string.IsNullOrWhiteSpace(message) ? $"Microsoft Graph error {error.ResponseStatusCode}." : message),
        };
    }
}
