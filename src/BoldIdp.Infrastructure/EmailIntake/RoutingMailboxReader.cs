using BoldIdp.Application.EmailIntake;

namespace BoldIdp.Infrastructure.EmailIntake;

/// <summary>
/// The <see cref="IMailboxReader"/> the application uses. Sends each call to the reader for the source's provider,
/// so the worker, service and controllers stay provider-neutral.
/// </summary>
public sealed class RoutingMailboxReader : IMailboxReader
{
    private readonly IReadOnlyDictionary<MailProvider, IMailboxReader> _readers;

    public RoutingMailboxReader(GraphMailboxReader microsoft365, GmailMailboxReader gmail)
        : this(new Dictionary<MailProvider, IMailboxReader>
        {
            [MailProvider.Microsoft365] = microsoft365,
            [MailProvider.GoogleWorkspace] = gmail,
        })
    {
    }

    private RoutingMailboxReader(IReadOnlyDictionary<MailProvider, IMailboxReader> readers)
    {
        _readers = readers;
    }

    /// <summary>For tests: any set of readers by provider. A static factory keeps one public constructor for DI.</summary>
    public static RoutingMailboxReader Create(IReadOnlyDictionary<MailProvider, IMailboxReader> readers) => new(readers);

    public IMailboxReader For(EmailSourceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return _readers.TryGetValue(config.Provider, out var reader)
            ? reader
            : throw new InvalidOperationException($"Mail provider '{config.Provider}' is not supported.");
    }

    public Task<MailboxTestResult> TestAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) =>
        For(config).TestAsync(config, credentialPath, cancellationToken);

    public Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) =>
        For(config).ListFoldersAsync(config, credentialPath, cancellationToken);

    public Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(EmailSourceConfig config, string? credentialPath, DateTimeOffset receivedAfterUtc, int max, CancellationToken cancellationToken = default) =>
        For(config).ListMessagesAsync(config, credentialPath, receivedAfterUtc, max, cancellationToken);

    public Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        For(config).GetAttachmentsAsync(config, credentialPath, messageId, cancellationToken);

    public Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        For(config).MarkReadAsync(config, credentialPath, messageId, cancellationToken);

    public Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default) =>
        For(config).MoveAsync(config, credentialPath, messageId, destinationFolderId, cancellationToken);

    public Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        For(config).DeleteAsync(config, credentialPath, messageId, cancellationToken);
}
