using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Constants shared by the email intake feature.
/// </summary>
public static class EmailIntakeConstants
{
    /// <summary>
    /// Tenant that owns integration sources.
    /// TEMPORARY: matches the hardcoded tenant in IntegrationSourcesController. Remove when SDK-015 Multi-Tenant Framework is implemented.
    /// </summary>
    public static readonly Guid IntegrationTenantId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    /// <summary>
    /// Value written to <c>UploadDocumentRequest.SourceSystem</c> for documents created from email.
    /// </summary>
    public const string SourceSystem = "EmailInbox";

    /// <summary>
    /// Serializer settings for <see cref="EmailSourceConfig"/>: camelCase names, enums as strings.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

/// <summary>Mail provider used by an Email source.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MailProvider
{
    /// <summary>Exchange Online through Microsoft Graph, app-only sign-in.</summary>
    Microsoft365 = 0,

    /// <summary>Gmail through the Gmail API, service account with domain-wide delegation.</summary>
    GoogleWorkspace = 1,
}

/// <summary>Which emails in the folder are read.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MailReadMode
{
    /// <summary>Only unread emails.</summary>
    UnreadOnly = 0,

    /// <summary>Every email not yet imported by this source.</summary>
    NotImported = 1,
}

/// <summary>How far back the first run looks.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MailStartFrom
{
    /// <summary>Only emails received after the source was created.</summary>
    NewOnly = 0,
    Last7Days = 1,
    Last30Days = 2,
}

/// <summary>What happens to an email after its attachments are imported.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MailAfterImport
{
    MarkReadAndMove = 0,
    MarkRead = 1,
    Delete = 2,
}

/// <summary>
/// Typed settings of an Email integration source, stored as JSON in <c>IntegrationSource.ConfigurationJson</c>.
/// Secrets are never stored here: <see cref="SecretVariableName"/> names the environment variable that holds the client secret.
/// </summary>
public sealed record EmailSourceConfig
{
    public static readonly IReadOnlyList<string> DefaultFileTypes = ["pdf", "png", "jpg", "jpeg"];

    /// <summary>Accepted by earlier versions and still in saved sources; dropped on reading, so those sources keep running for the other types.</summary>
    private static readonly string[] RetiredFileTypes = ["tif", "tiff", "docx", "doc"];

    public const int MinPollMinutes = 1;
    public const int MaxPollMinutes = 1440;
    public const int MinEmailsPerRun = 1;
    public const int MaxEmailsPerRunLimit = 200;
    public const int MaxFileSizeMbLimit = 100;

    public MailProvider Provider { get; init; } = MailProvider.Microsoft365;

    /// <summary>Microsoft Entra directory (tenant) id.</summary>
    public string DirectoryTenantId { get; init; } = string.Empty;

    /// <summary>Application (client) id of the app registration.</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>
    /// Name of the environment variable that holds the credential, never the credential itself:
    /// the client secret for Microsoft 365, the service account JSON key for Google Workspace.
    /// </summary>
    public string SecretVariableName { get; init; } = string.Empty;

    /// <summary>Mailbox address to read, e.g. invoices@contoso.com.</summary>
    public string Mailbox { get; init; } = string.Empty;

    /// <summary>Provider folder id (a label id for Gmail). Empty means the Inbox.</summary>
    public string FolderId { get; init; } = string.Empty;

    /// <summary>Display name of the folder, for the UI only.</summary>
    public string FolderName { get; init; } = "Inbox";

    public MailReadMode ReadMode { get; init; } = MailReadMode.UnreadOnly;

    public int PollMinutes { get; init; } = 5;

    public int MaxEmailsPerRun { get; init; } = 50;

    public MailStartFrom StartFrom { get; init; } = MailStartFrom.NewOnly;

    /// <summary>Allowed senders: full addresses or domains ("@contoso.com" or "contoso.com"). Empty allows everyone.</summary>
    public IReadOnlyList<string> AllowedSenders { get; init; } = [];

    /// <summary>Blocked senders, same format as <see cref="AllowedSenders"/>. Blocked wins over allowed.</summary>
    public IReadOnlyList<string> BlockedSenders { get; init; } = [];

    /// <summary>The subject must contain at least one keyword (case-insensitive). Empty accepts every subject.</summary>
    public IReadOnlyList<string> SubjectKeywords { get; init; } = [];

    /// <summary>Attachment extensions to import, without the dot.</summary>
    public IReadOnlyList<string> FileTypes { get; init; } = DefaultFileTypes;

    public int MaxFileSizeMb { get; init; } = 50;

    /// <summary>Inline images smaller than this are skipped (logos, signatures). 0 turns the rule off.</summary>
    public int SkipInlineImagesUnderKb { get; init; } = 20;

    public MailAfterImport AfterImport { get; init; } = MailAfterImport.MarkReadAndMove;

    /// <summary>Folder that imported emails are moved to when <see cref="AfterImport"/> is MarkReadAndMove.</summary>
    public string ImportedFolderId { get; init; } = string.Empty;

    public string ImportedFolderName { get; init; } = string.Empty;

    /// <summary>Folder for emails that could not be imported. Empty leaves them in place.</summary>
    public string FailedFolderId { get; init; } = string.Empty;

    public string FailedFolderName { get; init; } = string.Empty;

    /// <summary>
    /// Prefix of a folder id that names a Gmail label to create on first use, e.g. "new:Bold IDP/Imported".
    /// </summary>
    public const string NewLabelPrefix = "new:";

    /// <summary>Document type passed to processing. "Auto" lets classification decide.</summary>
    public string DocumentType { get; init; } = "Auto";

    /// <summary>
    /// Parses configuration JSON. Returns null when the JSON is empty or malformed.
    /// </summary>
    public static EmailSourceConfig? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var config = JsonSerializer.Deserialize<EmailSourceConfig>(json, EmailIntakeConstants.JsonOptions);
            return config?.FileTypes is null
                ? config
                : config with { FileTypes = config.FileTypes.Where(type => !RetiredFileTypes.Contains(NormalizeExtension(type), StringComparer.OrdinalIgnoreCase)).ToArray() };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, EmailIntakeConstants.JsonOptions);

    /// <summary>
    /// The folder to read: the configured folder id, or the well-known Inbox.
    /// </summary>
    public string EffectiveFolderId => !string.IsNullOrWhiteSpace(FolderId)
        ? FolderId.Trim()
        : Provider == MailProvider.GoogleWorkspace ? "INBOX" : "inbox";

    /// <summary>True when the folder id asks for a Gmail label to be created by name.</summary>
    public static bool IsNewLabel(string? folderId) =>
        !string.IsNullOrWhiteSpace(folderId) && folderId.StartsWith(NewLabelPrefix, StringComparison.Ordinal) && folderId.Length > NewLabelPrefix.Length;

    /// <summary>
    /// Returns the secret variable name, falling back to the source's credential path.
    /// </summary>
    public string ResolveSecretVariable(string? credentialPath) =>
        !string.IsNullOrWhiteSpace(SecretVariableName) ? SecretVariableName.Trim() : (credentialPath ?? string.Empty).Trim();

    /// <summary>
    /// Validates the settings needed to connect. Returns one message per problem; empty when valid.
    /// </summary>
    public IReadOnlyList<string> ValidateConnection(string? credentialPath = null)
    {
        var errors = new List<string>();
        var secretLabel = "Client secret variable";

        switch (Provider)
        {
            case MailProvider.Microsoft365:
                if (!Guid.TryParse(DirectoryTenantId, out _))
                {
                    errors.Add("Directory (tenant) ID must be a GUID.");
                }

                if (!Guid.TryParse(ClientId, out _))
                {
                    errors.Add("Application (client) ID must be a GUID.");
                }

                break;
            case MailProvider.GoogleWorkspace:
                // Signs in with the service account key; tenant and client ids are not used.
                secretLabel = "Service account key variable";
                break;
            default:
                errors.Add("Choose Microsoft 365 or Google Workspace.");
                break;
        }

        var secretVariable = ResolveSecretVariable(credentialPath);
        if (string.IsNullOrWhiteSpace(secretVariable))
        {
            errors.Add($"{secretLabel} name is required.");
        }
        else if (!IsEnvironmentVariableName(secretVariable))
        {
            errors.Add($"{secretLabel} must be an environment variable name (letters, digits, underscore), not the secret itself.");
        }

        if (!LooksLikeEmail(Mailbox))
        {
            errors.Add("Mailbox must be an email address.");
        }

        return errors;
    }

    /// <summary>
    /// Validates every setting, including schedule, filters and after-import handling.
    /// </summary>
    public IReadOnlyList<string> Validate(string? credentialPath = null)
    {
        var errors = new List<string>(ValidateConnection(credentialPath));

        if (PollMinutes is < MinPollMinutes or > MaxPollMinutes)
        {
            errors.Add($"Check interval must be between {MinPollMinutes} and {MaxPollMinutes} minutes.");
        }

        if (MaxEmailsPerRun is < MinEmailsPerRun or > MaxEmailsPerRunLimit)
        {
            errors.Add($"Emails per check must be between {MinEmailsPerRun} and {MaxEmailsPerRunLimit}.");
        }

        if (MaxFileSizeMb is < 1 or > MaxFileSizeMbLimit)
        {
            errors.Add($"Max file size must be between 1 and {MaxFileSizeMbLimit} MB.");
        }

        if (SkipInlineImagesUnderKb < 0)
        {
            errors.Add("Inline image size limit cannot be negative.");
        }

        if (FileTypes.Count == 0)
        {
            errors.Add("Choose at least one file type.");
        }
        else
        {
            var unsupported = FileTypes
                .Select(NormalizeExtension)
                .Where(type => !DefaultFileTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            if (unsupported.Length > 0)
            {
                errors.Add($"Unsupported file types: {string.Join(", ", unsupported)}. Supported: {string.Join(", ", DefaultFileTypes)}.");
            }
        }

        if (AfterImport == MailAfterImport.MarkReadAndMove && string.IsNullOrWhiteSpace(ImportedFolderId))
        {
            errors.Add("Choose the folder that imported emails are moved to.");
        }

        if (!string.IsNullOrWhiteSpace(ImportedFolderId) &&
            string.Equals(ImportedFolderId.Trim(), EffectiveFolderId, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("The imported-emails folder must be different from the folder being read.");
        }

        return errors;
    }

    /// <summary>
    /// The earliest received time to read, based on <see cref="StartFrom"/>.
    /// </summary>
    public DateTimeOffset ResolveReceivedAfter(DateTimeOffset sourceCreatedAtUtc, DateTimeOffset nowUtc) => StartFrom switch
    {
        MailStartFrom.Last7Days => nowUtc.AddDays(-7),
        MailStartFrom.Last30Days => nowUtc.AddDays(-30),
        _ => sourceCreatedAtUtc,
    };

    internal static string NormalizeExtension(string value) => (value ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();

    private static bool IsEnvironmentVariableName(string value) =>
        value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !char.IsAsciiDigit(value[0]);

    private static bool LooksLikeEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        var at = trimmed.IndexOf('@');
        return at > 0 && at == trimmed.LastIndexOf('@') && trimmed.IndexOf('.', at) > at + 1 && !trimmed.EndsWith('.') && !trimmed.Contains(' ');
    }
}
