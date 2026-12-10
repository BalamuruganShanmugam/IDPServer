using BoldIdp.Application.Abstractions;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Infrastructure.FolderIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Infrastructure.SftpIntake;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Infrastructure.EmailIntake;

public static class EmailIntakeInfrastructureRegistration
{
    /// <summary>
    /// S-009C. ConnectorMode "Fake" (default): simulated mailboxes, nothing leaves the server.
    /// "Live": real Microsoft 365 / Gmail sign-in and mailbox access, and IMAP (Outlook or Gmail) with OAuth 2.0. Storage defaults to File in Live mode and Memory in Fake mode.
    /// </summary>
    public static IServiceCollection AddEmailIntakeInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(EmailIntakeOptions.SectionName).Get<EmailIntakeOptions>() ?? new EmailIntakeOptions();
        var storage = string.IsNullOrWhiteSpace(options.Storage.Mode) ? (options.IsLive ? "File" : "Memory") : options.Storage.Mode;

        services.AddSingleton<IEmailActivityRepository, InMemoryEmailActivityRepository>();
        services.AddSingleton<IEmailSourceLock, InMemoryEmailSourceLock>();
        services.AddSingleton<IEmailIntakeState, InMemoryEmailIntakeState>();
        services.AddSingleton<IOAuthStateStore, InMemoryOAuthStateStore>();

        if (string.Equals(storage, "File", StringComparison.OrdinalIgnoreCase))
        {
            var paths = EmailIntakeStoragePaths.From(options);
            Directory.CreateDirectory(paths.Keys);
            services.AddSingleton(paths);

            // Without a persisted key ring, tokens saved before a restart (or on IIS without a user profile) could not be decrypted.
            var protection = services.AddDataProtection().SetApplicationName("BoldIdp.Server").PersistKeysToFileSystem(new DirectoryInfo(paths.Keys));
            if (OperatingSystem.IsWindows())
            {
                protection.ProtectKeysWithDpapi();
            }

            services.AddSingleton<IEmailSourceRepository, FileEmailSourceRepository>();
            services.AddSingleton<IMailboxConnectionStore, FileMailboxConnectionStore>();
            services.AddSingleton<IFolderSourceRepository, FileFolderSourceRepository>();
            services.AddSingleton<ISftpSourceRepository, FileSftpSourceRepository>();
            services.AddSingleton<ISftpLedger, FileSftpLedger>();
            services.AddSingleton<IEmailImportLedger, FileEmailImportLedger>();
        }
        else
        {
            services.AddSingleton<IEmailSourceRepository, InMemoryEmailSourceRepository>();
            services.AddSingleton<IMailboxConnectionStore, InMemoryMailboxConnectionStore>();
            services.AddSingleton<IFolderSourceRepository, InMemoryFolderSourceRepository>();
            services.AddSingleton<ISftpSourceRepository, InMemorySftpSourceRepository>();
            services.AddSingleton<ISftpLedger, InMemorySftpLedger>();
            services.AddSingleton<IEmailImportLedger, InMemoryEmailImportLedger>();
        }

        // S-009D watched folders share the activity log, state and lock registered above.
        services.AddSingleton<IFolderFileSystem, PhysicalFolderFileSystem>();

        // S-009F SFTP sources share the activity log and lock registered above. Data Protection is registered by API intake.
        services.AddSingleton<ISftpConnector, SshNetSftpConnector>();
        services.AddSingleton<ISftpSecretProtector, DataProtectionSftpSecretProtector>();

        services.AddHttpClient(OAuthProviderBase.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(LiveMailboxConnectorBase.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(100));
        services.AddSingleton<IMailboxOAuthProvider, MicrosoftOAuthProvider>();
        services.AddSingleton<IMailboxOAuthProvider, GoogleOAuthProvider>();

        if (options.IsLive)
        {
            services.AddSingleton<LiveMailboxAccess>();
            // Scoped: ISecretResolver is scoped (it reads environment variables from the database).
            services.AddScoped<IMailboxAccess>(sp => new ImapAwareMailboxAccess(sp.GetRequiredService<LiveMailboxAccess>(), sp.GetRequiredService<IMailboxConnectionStore>(), sp.GetRequiredService<ISecretResolver>()));
            services.AddSingleton<IMailboxConnector, GraphMailboxConnector>();
            services.AddSingleton<IMailboxConnector, GmailMailboxConnector>();
            services.AddSingleton<IMailboxConnector, ImapMailboxConnector>();
        }
        else
        {
            services.AddSingleton<FakeMailboxStore>();
            services.AddSingleton<FakeMailboxAccess>();
            services.AddScoped<IMailboxAccess>(sp => new ImapAwareMailboxAccess(sp.GetRequiredService<FakeMailboxAccess>(), sp.GetRequiredService<IMailboxConnectionStore>(), sp.GetRequiredService<ISecretResolver>()));
            services.AddSingleton<IMailboxConnector, FakeMicrosoft365Connector>();
            services.AddSingleton<IMailboxConnector, FakeGmailConnector>();
            services.AddSingleton<IMailboxConnector, FakeImapConnector>();
        }

        return services;
    }
}
