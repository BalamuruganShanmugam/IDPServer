using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Ai;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Identity;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BoldIdp.HostingTests;

/// <summary>Stand-ins for services outside this computer. They show that the library asks the right thing and passes the answer on, not that the real service works.</summary>
internal static class StandIns
{
    public static void Use<T>(this BoldIdpOptions options, T standIn) where T : class => options.ReplaceServices += services =>
    {
        services.RemoveAll<T>();
        services.AddSingleton(standIn);
    };
}

/// <summary>An SFTP server with one folder.</summary>
internal sealed class SftpStandIn : ISftpConnector
{
    public const string Fingerprint = "SHA256:AbCdEfGhIjKlMnOpQrStUvWxYz0123456789abcdefg";

    public System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files { get; } = new();

    public required string Password { get; init; }

    public Task<ISftpSession> ConnectAsync(SftpConnectionRequest request, CancellationToken cancellationToken = default)
    {
        var key = new SftpHostKey("ssh-ed25519", Fingerprint);
        return request.Password == Password
            ? Task.FromResult<ISftpSession>(new Session(this, key))
            : throw new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed.", key);
    }

    public SftpKeyInfo InspectKey(string privateKey, string? passphrase) => new("ssh-ed25519", "test key");

    private sealed class Session(SftpStandIn server, SftpHostKey key) : ISftpSession
    {
        public SftpHostKey HostKey => key;

        public bool DirectoryExists(string path) => true;

        public bool FileExists(string path) => server.Files.ContainsKey(path);

        public IReadOnlyList<SftpRemoteFile> ListFiles(string root, bool recursive, int maxDepth, IReadOnlyCollection<string> excludedFolders) =>
            [.. server.Files.Where(f => f.Key.StartsWith(root + "/", StringComparison.Ordinal))
                .Select(f => new SftpRemoteFile(f.Key, f.Key[(root.Length + 1)..], Path.GetFileName(f.Key), f.Value.Length, DateTimeOffset.UtcNow.Date))];

        public byte[] Download(string path, long maxBytes) => server.Files[path];

        public void EnsureDirectory(string path) { }

        public void Rename(string fromPath, string toPath)
        {
            if (server.Files.TryRemove(fromPath, out var content)) server.Files[toPath] = content;
        }

        public void Delete(string path) => server.Files.TryRemove(path, out _);

        public void WriteSmallFile(string path, byte[] content) => server.Files[path] = content;

        public void Dispose() { }
    }
}

/// <summary>A mailbox of the earlier design with one email.</summary>
internal sealed class MailboxStandIn(byte[] attachment) : IMailboxReader
{
    public List<string> Read { get; } = [];

    public Task<MailboxTestResult> TestAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new MailboxTestResult(true, "Success", config.Mailbox, [], 1));

    public Task<IReadOnlyList<MailboxFolder>> ListFoldersAsync(EmailSourceConfig config, string? credentialPath, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MailboxFolder>>([new MailboxFolder("inbox", "Inbox", "Inbox", 1, 1)]);

    public Task<IReadOnlyList<MailboxMessage>> ListMessagesAsync(EmailSourceConfig config, string? credentialPath, DateTimeOffset receivedAfterUtc, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MailboxMessage>>([new MailboxMessage("mail-1", "<mail-1@example.test>", "Invoice", "vendor@example.test", DateTimeOffset.UtcNow, false, true)]);

    public Task<IReadOnlyList<MailboxAttachment>> GetAttachmentsAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MailboxAttachment>>([new MailboxAttachment("file-1", "invoice.pdf", "application/pdf", attachment.Length, false, attachment)]);

    public Task MarkReadAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default)
    {
        Read.Add(messageId);
        return Task.CompletedTask;
    }

    public Task MoveAsync(EmailSourceConfig config, string? credentialPath, string messageId, string destinationFolderId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DeleteAsync(EmailSourceConfig config, string? credentialPath, string messageId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Microsoft's sign-in page: every code belongs to the same mailbox.</summary>
internal sealed class MailboxSignInStandIn(string account) : IMailboxOAuthProvider
{
    public EmailSourceType Type => EmailSourceType.Microsoft365;

    public string RouteName => "microsoft";

    public bool IsConfigured => true;

    public string BuildAuthorizationUrl(string state, string codeChallenge, string redirectUri) =>
        $"https://login.example.test/?state={state}&redirect_uri={Uri.EscapeDataString(redirectUri)}";

    public Task<OAuthTokenResult> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken = default) =>
        Task.FromResult(new OAuthTokenResult("access", 3600, "refresh", "mail"));

    public Task<OAuthTokenResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) => ExchangeCodeAsync(string.Empty, string.Empty, string.Empty, cancellationToken);

    public Task<string> GetAccountAsync(string accessToken, CancellationToken cancellationToken = default) => Task.FromResult(account);

    public Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>A OneDrive with one file.</summary>
internal sealed class OneDriveStandIn : IOneDriveService
{
    public Task<OneDriveConnectionResult> TestConnectionAsync(OneDriveConnectionOptions options, CancellationToken cancellationToken = default) =>
        options.DriveId == "refused" ? throw new UnauthorizedAccessException("Microsoft refused the sign-in.")
            : Task.FromResult(new OneDriveConnectionResult { IsConnected = true, UserDisplayName = options.DriveId });

    public Task<IReadOnlyList<OneDriveFileDto>> FetchFilesAsync(OneDriveFetchOptions options, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<OneDriveFileDto>>([new OneDriveFileDto { Id = "1", Name = "invoice.pdf" }]);
}

/// <summary>A database with one table that somebody else made.</summary>
internal sealed class DatabaseStandIn : IDatabaseDestinationDispatcher
{
    public const string Configuration = """{"dbType":"PostgreSQL","authMode":"sql","server":"db.example.test:5432","database":"erp","user":"idp","secret":"made-up","schema":"public","table":"Invoices"}""";

    public bool Down { get; set; }

    public Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) => Task.FromResult(new DatabaseOperationResult(true, target.Database));

    public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DatabaseColumn>>([new DatabaseColumn("Number", target.Table, true)]);

    public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DatabaseTableSummary>>([new DatabaseTableSummary("Invoices", false)]);

    public Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DatabaseTableInfo(target.Table, true, false, []));

    public Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default) => Task.FromResult(new DatabaseOperationResult(!Down, Down ? "The database is down." : "written"));

    public Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DatabaseOperationResult(true, "changed"));
}

/// <summary>A mail server that keeps what it gets.</summary>
internal sealed class MailServerStandIn : IInvitationEmailSender
{
    public List<InvitationEmail> Sent { get; } = [];

    public Task<InvitationDelivery> SendAsync(InvitationEmail email, CancellationToken cancellationToken = default)
    {
        Sent.Add(email);
        return Task.FromResult(InvitationDelivery.Sent);
    }
}

/// <summary>An AI service that accepts one key.</summary>
internal sealed class AiStandIn(string key, string answer) : IAiClient
{
    public Task<AiCompletionResult> CompleteJsonAsync(AiConnection connection, AiJsonRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(connection.ApiKey == key ? AiCompletionResult.Ok(answer, 1, 1) : AiCompletionResult.Fail(AiFailure.Auth, "The key was refused."));
}

/// <summary>OCR that always reads the same text.</summary>
internal sealed class OcrStandIn(string text) : IOcrProvider
{
    public Task<OcrResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default) => Task.FromResult(new OcrResult(document.Id, "stand-in", text, 0.9m));
}
