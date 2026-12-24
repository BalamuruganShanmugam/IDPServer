using BoldIdp.Application.Abstractions;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Infrastructure.FolderIntake;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Infrastructure.SftpIntake;
using BoldIdp.Infrastructure.Repositories.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Infrastructure.EmailIntake;

public static class EmailIntakeInfrastructureRegistration
{
    /// <summary>
    /// S-009C. ConnectorMode "Fake" (development only): simulated mailboxes, nothing leaves the server.
    /// "Live" (default): real Microsoft 365 / Gmail sign-in and mailbox access, and IMAP (Outlook or Gmail) with OAuth 2.0.
    /// The stores here are in memory; <see cref="UseEmailIntakeDatabase"/> replaces them when a database is configured.
    /// </summary>
    public static IServiceCollection AddEmailIntakeInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(EmailIntakeOptions.SectionName).Get<EmailIntakeOptions>() ?? new EmailIntakeOptions();

        services.AddSingleton<IEmailActivityRepository, InMemoryEmailActivityRepository>();
        services.AddSingleton<IEmailSourceLock, InMemoryEmailSourceLock>();
        services.AddSingleton<IEmailIntakeState, InMemoryEmailIntakeState>();
        services.AddSingleton<IOAuthStateStore, InMemoryOAuthStateStore>();

        services.AddSingleton<IEmailSourceRepository, InMemoryEmailSourceRepository>();
        services.AddSingleton<IMailboxConnectionStore, InMemoryMailboxConnectionStore>();
        services.AddSingleton<IFolderSourceRepository, InMemoryFolderSourceRepository>();
        services.AddSingleton<ISftpSourceRepository, InMemorySftpSourceRepository>();
        services.AddSingleton<ISftpLedger, InMemorySftpLedger>();
        services.AddSingleton<IEmailImportLedger, InMemoryEmailImportLedger>();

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

    /// <summary>Email, folder and SFTP sources, mailbox sign-ins and import ledgers in the database. Called only when database persistence is on.</summary>
    public static IServiceCollection UseEmailIntakeDatabase(this IServiceCollection services)
    {
        services.AddSingleton<IEmailSourceRepository, DatabaseEmailSourceRepository>();
        services.AddSingleton<IMailboxConnectionStore, DatabaseMailboxConnectionStore>();
        services.AddSingleton<IFolderSourceRepository, DatabaseFolderSourceRepository>();
        services.AddSingleton<ISftpSourceRepository, DatabaseSftpSourceRepository>();
        services.AddSingleton<ISftpLedger, DatabaseSftpLedger>();
        services.AddSingleton<IEmailImportLedger, DatabaseEmailImportLedger>();
        // Every instance now sees every source, so the poll lock must be shared too.
        services.AddSingleton<IEmailSourceLock, DatabaseIntakeSourceLock>();
        return services;
    }
}
