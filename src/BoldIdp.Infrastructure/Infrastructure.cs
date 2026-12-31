using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Extraction;
using BoldIdp.Domain;
using BoldIdp.Domain.Integrations;
using Bold.IDP.Infrastructure.Storage;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using BoldIdp.SharedKernel;
using Syncfusion.OCRProcessor;
using BoldIdp.Application.Processing;
using Syncfusion.SmartDataExtractor;

namespace BoldIdp.Infrastructure;

/// <summary>
/// Where Bold IDP keeps its own data. Bound to the <c>Database</c> section.
/// Docker example: <c>Database__Provider=PostgreSql</c>, <c>Database__ConnectionString=Host=db;Database=boldidp;...</c>.
/// </summary>
public sealed class DatabaseOptions
{
    /// <summary>InMemory (default, nothing survives a restart), PostgreSql or SqlServer. Case-insensitive.</summary>
    public string Provider { get; init; } = string.Empty;

    public string ConnectionString { get; init; } = string.Empty;

    /// <summary>How often changed data is written to the database, in seconds. Data is also written at shutdown.</summary>
    public int FlushIntervalSeconds { get; init; } = 2;

    /// <summary>How many times start-up retries reaching the database (2 seconds apart) before failing, so the API can start before the database is ready.</summary>
    public int StartupRetryCount { get; init; } = 30;

    public int CommandTimeoutSeconds { get; init; } = 60;

    /// <summary>
    /// True (default): Bold IDP applies its EF Core migrations at start-up. False: the DBA applies the release SQL script
    /// (generated with <c>dotnet ef migrations script --idempotent</c>) and start-up stops if any migration is missing.
    /// </summary>
    public bool ApplyMigrationsOnStartup { get; init; } = true;
}

public static class DependencyInjection
{
    /// <summary>REST destinations stay at the configured address: a redirect is reported as an error (0001).</summary>
    private static HttpMessageHandler RestHandler(IServiceProvider services) => RestHttpHandler.Create(services.GetRequiredService<BoldIdp.Application.Integrations.RestHostPolicy>(), services.GetService<RestDial>()?.ConnectAsync);

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<Bold.IDP.Infrastructure.Options.StorageOptions>(configuration.GetSection("Storage"));
        services.Configure<DatabaseOptions>(configuration.GetSection("Database"));

        // Repositories stay the in-process working set; when Database:Provider is PostgreSql or SqlServer each one is
        // restored from the database at first use and changes are written back (see Persistence/).
        services.AddSingleton<InMemoryDocumentRepository>(sp => sp.RestorePersistentState(new InMemoryDocumentRepository()));
        services.AddSingleton<IDocumentRepository>(sp => sp.GetRequiredService<InMemoryDocumentRepository>());
        services.AddSingleton<BoldIdp.Application.Documents.IDocumentListStore, BoldIdp.Application.Documents.InMemoryDocumentListStore>();
        services.AddSingleton<InMemoryDocumentExtractionRepository>(sp => sp.RestorePersistentState(ActivatorUtilities.CreateInstance<InMemoryDocumentExtractionRepository>(sp)));
        services.AddSingleton<IDocumentExtractionRepository>(sp => sp.GetRequiredService<InMemoryDocumentExtractionRepository>());
        services.AddSingleton<IExtractionStorageService, ExtractionStorageService>();
        services.AddSingleton<ISyncfusionLayoutFieldExtractor, SyncfusionLayoutFieldExtractor>();
        services.AddSingleton<IDocumentStorageService, Bold.IDP.Infrastructure.Storage.DocumentContentStorageService>();
        services.AddOptions<OcrOptions>().BindConfiguration(OcrOptions.SectionName);
        services.AddSingleton<IOcrProvider, SyncfusionOcrProvider>();
        services.AddSingleton<BoldIdp.Application.Abstractions.Viewer.IViewerPdfConverter, SyncfusionViewerPdfConverter>();
        services.AddSingleton<SyncfusionDocumentExtractionProvider>();
        services.AddSingleton<IExtractionProvider>(sp => sp.GetRequiredService<SyncfusionDocumentExtractionProvider>());
        services.AddSingleton<BoldIdp.Application.Processing.IExtractionReplay>(sp => sp.GetRequiredService<SyncfusionDocumentExtractionProvider>());
        services.AddSingleton<ISmartDocumentTypeDetector, SyncfusionDocumentTypeDetector>();
        services.AddSingleton<Bold.IDP.Infrastructure.Storage.Local.LocalDocumentStorageService>();
        services.AddSingleton<Bold.IDP.Infrastructure.Storage.ObjectStoreDocumentStorageService>();
        services.AddSingleton<Bold.IDP.Application.Abstractions.Storage.IDocumentStorageService>(sp => sp.GetRequiredService<Bold.IDP.Infrastructure.Storage.ObjectStoreDocumentStorageService>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDocumentRepository>(sp => sp.RestorePersistentState(new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDocumentRepository()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDocumentRepository>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryProcessingJobRepository>(sp => sp.RestorePersistentState(new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryProcessingJobRepository()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryProcessingJobRepository>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemorySchemaPackageRepository>(sp => sp.RestorePersistentState(ActivatorUtilities.CreateInstance<BoldIdp.Infrastructure.Repositories.InMemory.InMemorySchemaPackageRepository>(sp)));
        services.AddSingleton<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemorySchemaPackageRepository>());
        services.AddSingleton<BoldIdp.Application.SchemaPackages.IPackageVersionStore, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryPackageVersionStore>();
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewRepository>(sp => sp.RestorePersistentState(new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewRepository()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewRepository>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewLockRepository>(sp => sp.RestorePersistentState(new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewLockRepository()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewLockRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewLockRepository>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewAuditRepository>(sp => sp.RestorePersistentState(new BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewAuditRepository()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewAuditRepository>());
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDeliveryRecordRepository, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDeliveryRecordRepository>();
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDeliveryAttemptRepository, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryDeliveryAttemptRepository>();
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportEventRepository>();
        // Export History is the in-memory store; the auditing decorator also writes each event to the document audit trail (S-009A §10).
        services.AddScoped<BoldIdp.Application.Abstractions.Repositories.IExportEventRepository>(sp => new BoldIdp.Application.Exports.AuditingExportEventRepository(
            sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportEventRepository>(),
            sp.GetRequiredService<BoldIdp.Application.Abstractions.Repositories.IExportJobRepository>(),
            sp.GetRequiredService<BoldIdp.Domain.IDocumentRepository>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BoldIdp.Application.Exports.AuditingExportEventRepository>>()));
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IExportExecutionLock, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportExecutionLock>();
        services.AddSingleton<BoldIdp.Infrastructure.Connectors.InMemoryConnectorCredentialProvider>();
        services.AddSingleton<BoldIdp.Application.Exports.Connectors.IConnectorCredentialProvider>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Connectors.InMemoryConnectorCredentialProvider>());
        services.AddHttpClient<BoldIdp.Application.Exports.Connectors.IDestinationConnector, BoldIdp.Infrastructure.Connectors.RestDestinationConnector>(c => c.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(RestHandler);
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IExportJobRepository, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryExportJobRepository>();
        services.AddSingleton<BoldIdp.Application.Reviews.Creation.IExtractionSchemaService, BoldIdp.Infrastructure.Repositories.InMemory.PlaceholderExtractionSchemaService>();
        services.AddSingleton<BoldIdp.Application.Reviews.Creation.ITenantReviewConfigurationProvider, BoldIdp.Infrastructure.Repositories.InMemory.DefaultTenantReviewConfigurationProvider>();
        services.AddSingleton<BoldIdp.Application.Reviews.Authorization.IReviewerRoleLookup, BoldIdp.Application.Reviews.Assignment.ReviewerRoleLookup>();
        services.AddSingleton<BoldIdp.Application.Reviews.IPlaceholderReviewDependency>(sp => (BoldIdp.Application.Reviews.IPlaceholderReviewDependency)sp.GetRequiredService<BoldIdp.Application.Reviews.Creation.IExtractionSchemaService>());
        services.AddSingleton<BoldIdp.Application.Reviews.IPlaceholderReviewDependency>(sp => (BoldIdp.Application.Reviews.IPlaceholderReviewDependency)sp.GetRequiredService<BoldIdp.Application.Reviews.Creation.ITenantReviewConfigurationProvider>());
        services.AddSingleton<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewEventPublisher>();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewEventPublisher>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewEventPublisher>());
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewEventSource>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewEventPublisher>());
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewFailedEventStore, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewFailedEventStore>();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewDeadLetterStore, BoldIdp.Infrastructure.Repositories.InMemory.InMemoryReviewDeadLetterStore>();
        services.AddSingleton<Bold.IDP.Infrastructure.Queues.InMemory.InMemoryBackgroundJobQueue>();
        services.AddSingleton<Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue>(sp => sp.GetRequiredService<Bold.IDP.Infrastructure.Queues.InMemory.InMemoryBackgroundJobQueue>());
        services.AddSingleton<BoldIdp.Application.Processing.IRematchQueue, Bold.IDP.Infrastructure.Queues.InMemory.InMemoryRematchQueue>();
        BoldIdp.Infrastructure.Identity.IdentityInfrastructureRegistration.AddIdentityInfrastructure(services);
        BoldIdp.Infrastructure.EmailIntake.EmailIntakeInfrastructureRegistration.AddEmailIntakeInfrastructure(services, configuration);
        BoldIdp.Infrastructure.ApiIntake.ApiIntakeInfrastructureRegistration.AddApiIntakeInfrastructure(services, configuration);

        // Integration repositories (sources and destinations)
        services.AddSingleton<InMemoryIntegrationSourceRepository>(sp => sp.RestorePersistentState(new InMemoryIntegrationSourceRepository()));
        services.AddSingleton<IIntegrationSourceRepository>(sp =>
        {
            var repository = sp.GetRequiredService<InMemoryIntegrationSourceRepository>();
            BuiltinWebUploadSource.EnsureAsync(repository).GetAwaiter().GetResult();
            return repository;
        });
        services.AddSingleton<InMemoryIntegrationDestinationRepository>(sp => sp.RestorePersistentState(new InMemoryIntegrationDestinationRepository()));
        services.AddSingleton<IIntegrationDestinationRepository>(sp => sp.GetRequiredService<InMemoryIntegrationDestinationRepository>());

        // Secret protection & environment variables
        services.AddSingleton<ISecretProtector>(sp => AesGcmSecretProtector.Create(configuration,
            allowDevelopmentKey: sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName is null or "Development" or "Testing"));
        services.AddSingleton<InMemoryEnvironmentVariableRepository>(sp => sp.RestorePersistentState(new InMemoryEnvironmentVariableRepository()));
        services.AddSingleton<IEnvironmentVariableRepository>(sp => sp.GetRequiredService<InMemoryEnvironmentVariableRepository>());
        services.AddScoped<BoldIdp.Application.Integrations.EnvironmentVariableService>();
        services.AddScoped<ISecretResolver, SecretResolver>();
        BoldIdp.Infrastructure.Ai.AiInfrastructureRegistration.AddAiInfrastructure(services);
        services.AddOptions<BoldIdp.Application.Integrations.RestHostOptions>().BindConfiguration(BoldIdp.Application.Integrations.RestHostOptions.SectionName)
            .Validate(BoldIdp.Application.Integrations.RestHostPolicy.IsValid, "Rest:AllowedPrivateServers must list servers as name:port, for example erp.company.local:443.")
            .ValidateOnStart();
        services.AddSingleton<BoldIdp.Application.Integrations.RestHostPolicy>();
        services.AddHttpClient(nameof(RestDestinationDispatcher)).ConfigurePrimaryHttpMessageHandler(RestHandler);
        services.AddScoped<IRestDestinationDispatcher, RestDestinationDispatcher>();
        services.AddScoped<IDatabaseDestinationDispatcher, DatabaseDestinationDispatcher>();
        services.AddScoped<ISftpDestinationDispatcher, SftpDestinationDispatcher>();
        services.AddScoped<BoldIdp.Application.Integrations.DestinationOperationsService>();
        services.AddScoped<BoldIdp.Application.Integrations.DestinationService>();
        services.AddScoped<BoldIdp.Application.Integrations.IntegrationSourceService>();
        services.AddSingleton<LocalWebhookInbox>();
        services.AddSingleton<ILocalWebhookInbox>(sp => sp.GetRequiredService<LocalWebhookInbox>());
        services.AddSingleton<ISimpleIntegrationTrialService>(sp =>
        {
            var trial = new SimpleIntegrationTrialService(
                sp.GetRequiredService<IIntegrationSourceRepository>(),
                sp.GetRequiredService<IIntegrationDestinationRepository>(),
                sp.GetRequiredService<ILocalWebhookInbox>(),
                sp.GetRequiredService<ILogger<SimpleIntegrationTrialService>>());
            return trial;
        });
        services.AddHttpClient(nameof(OneDriveService));
        services.AddScoped<IOneDriveService, OneDriveService>();

        // Email intake (Microsoft 365 via Graph, Google Workspace via the Gmail API). Singletons: the readers cache API clients,
        // the router picks one per source's provider, and the store holds run history.
        services.AddSingleton<BoldIdp.Infrastructure.EmailIntake.GraphMailboxReader>();
        services.AddSingleton<BoldIdp.Infrastructure.EmailIntake.GmailMailboxReader>();
        services.AddSingleton<BoldIdp.Application.EmailIntake.IMailboxReader, BoldIdp.Infrastructure.EmailIntake.RoutingMailboxReader>();
        services.AddSingleton<BoldIdp.Application.EmailIntake.IEmailIntakeRunStore, BoldIdp.Infrastructure.EmailIntake.InMemoryEmailIntakeRunStore>();

        // Document file storage: Local, S3, AzureBlob or GoogleCloudStorage (Storage:Provider).
        services.AddBoldIdpObjectStorage();

        // Database: InMemory (default), PostgreSql or SqlServer (Database:Provider).
        if (services.AddBoldIdpPersistence(configuration))
        {
            // Documents and reviews are read from and written to their own tables on every call (no in-process copy).
            services.AddSingleton<IDocumentRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseDocumentRepository>();
            services.AddSingleton<BoldIdp.Application.Documents.IDocumentListStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseDocumentListStore>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseDocumentRecordRepository>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewRepository>();
            services.AddSingleton<IDocumentExtractionRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseDocumentExtractionRepository>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IProcessingJobRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseProcessingJobRepository>();
            services.AddSingleton<Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue, Bold.IDP.Infrastructure.Queues.DatabaseBackgroundJobQueue>();
            services.AddSingleton<BoldIdp.Application.Processing.IRematchQueue, Bold.IDP.Infrastructure.Queues.DatabaseRematchQueue>();
            services.AddSingleton<BoldIdp.Application.SchemaPackages.Catalog.ISchemaAdministrationState, BoldIdp.Infrastructure.Repositories.Database.DatabaseSchemaAdministrationState>();
            services.AddSingleton<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseSchemaPackageRepository>();
            // REQ-2: package version snapshots and review pins, on the generic entity table (no migration).
            services.AddSingleton<BoldIdp.Application.SchemaPackages.IPackageVersionStore, BoldIdp.Infrastructure.Repositories.Database.DatabasePackageVersionStore>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewAuditRepository>();
            services.AddSingleton<BoldIdp.Application.Monitoring.IMonitoringReadStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseMonitoringReadStore>();
            // Exports, review events and email intake: also stored in the database, so a restart loses nothing and every server instance sees the same data.
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IExportJobRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseExportJobRepository>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDeliveryRecordRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseDeliveryRecordRepository>();
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDeliveryAttemptRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseDeliveryAttemptRepository>();
            services.AddSingleton<BoldIdp.Infrastructure.Repositories.Database.DatabaseExportEventRepository>();
            services.AddScoped<BoldIdp.Application.Abstractions.Repositories.IExportEventRepository>(sp => new BoldIdp.Application.Exports.AuditingExportEventRepository(
                sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.Database.DatabaseExportEventRepository>(),
                sp.GetRequiredService<BoldIdp.Application.Abstractions.Repositories.IExportJobRepository>(),
                sp.GetRequiredService<BoldIdp.Domain.IDocumentRepository>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BoldIdp.Application.Exports.AuditingExportEventRepository>>()));
            services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IExportExecutionLock, BoldIdp.Infrastructure.Repositories.Database.DatabaseExportExecutionLock>();
            services.AddSingleton<BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewEventOutbox>();
            services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewEventPublisher>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewEventOutbox>());
            services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewEventSource>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewEventOutbox>());
            services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewFailedEventStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewFailedEventStore>();
            services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewDeadLetterStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseReviewDeadLetterStore>();
            services.AddSingleton<BoldIdp.Application.EmailIntake.IEmailIntakeRunStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseEmailIntakeRunStore>();
            BoldIdp.Infrastructure.ApiIntake.ApiIntakeInfrastructureRegistration.UseApiIntakeDatabase(services);
            BoldIdp.Infrastructure.EmailIntake.EmailIntakeInfrastructureRegistration.UseEmailIntakeDatabase(services);
            services.AddSingleton<BoldIdp.Infrastructure.Repositories.Database.DatabaseIntegrationDestinationRepository>();
            services.AddSingleton<IIntegrationDestinationRepository>(sp => sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.Database.DatabaseIntegrationDestinationRepository>());
            services.AddHostedService<BoldIdp.Infrastructure.Repositories.Database.DestinationSecretUpgrade>();
            services.AddSingleton<IEnvironmentVariableRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseEnvironmentVariableRepository>();
            // AI settings and usage, on the generic entity table (no migration).
            BoldIdp.Infrastructure.Ai.AiInfrastructureRegistration.UseAiDatabase(services);
            // Users, sign-in sessions and admin audit events survive restarts (replace the in-memory identity stores).
            services.AddSingleton<BoldIdp.Application.Identity.ITenantUserRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseTenantUserRepository>();
            services.AddSingleton<BoldIdp.Application.Identity.IAuthSessionStore, BoldIdp.Infrastructure.Repositories.Database.DatabaseAuthSessionStore>();
            services.AddSingleton<BoldIdp.Application.Identity.IAdminAuditEventRepository, BoldIdp.Infrastructure.Repositories.Database.DatabaseAdminAuditEventRepository>();
            services.AddSingleton<BoldIdp.Infrastructure.Repositories.Database.DatabaseIntegrationSourceRepository>();
            services.AddHostedService<BoldIdp.Infrastructure.Repositories.Database.SourceSecretUpgrade>();
            services.AddSingleton<IIntegrationSourceRepository>(sp =>
            {
                var repository = sp.GetRequiredService<BoldIdp.Infrastructure.Repositories.Database.DatabaseIntegrationSourceRepository>();
                BuiltinWebUploadSource.EnsureAsync(repository).GetAwaiter().GetResult();
                return repository;
            });
        }

        return services;
    }
}

public sealed class InMemoryDocumentRepository : IDocumentRepository, BoldIdp.Infrastructure.Persistence.IPersistentCollection
{
    private readonly ConcurrentDictionary<Guid, DocumentContext> _documents = new();

    string BoldIdp.Infrastructure.Persistence.IPersistentCollection.Kind => "document-context";

    Type BoldIdp.Infrastructure.Persistence.IPersistentCollection.EntityType => typeof(DocumentContext);

    IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> BoldIdp.Infrastructure.Persistence.IPersistentCollection.ExportItems() =>
        _documents.Values.Select(document => new BoldIdp.Infrastructure.Persistence.PersistentItem(document.Id.ToString("D"), document.TenantId, document)).ToArray();

    void BoldIdp.Infrastructure.Persistence.IPersistentCollection.ImportItems(IReadOnlyCollection<BoldIdp.Infrastructure.Persistence.PersistentItem> items)
    {
        foreach (var document in items.Select(item => item.Entity).OfType<DocumentContext>())
        {
            _documents[document.Id] = document;
        }
    }

    public InMemoryDocumentRepository()
    {
    }

    public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<DocumentContext> snapshot = _documents.Values.OrderByDescending(x => x.UploadedAtUtc).ToArray();
        return Task.FromResult(snapshot);
    }

    public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        _documents.TryGetValue(id, out var document);
        return Task.FromResult(document);
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_documents.TryRemove(id, out _));

    public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default)
    {
        document.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _documents.AddOrUpdate(document.Id, document, (_, _) => document);
        return Task.CompletedTask;
    }

    public void Clear()
    {
        _documents.Clear();
    }
}

public sealed class SyncfusionDocumentExtractionProvider : IExtractionProvider, BoldIdp.Application.Processing.IExtractionReplay
{
    private const string SmartExtractionEngineName = ExtractionEngineNames.SyncfusionSmartDataExtraction;

    public const string NoOutputReason = "NoOutput";
    public const string UnreadableOutputReason = "UnreadableOutput";

    private readonly IOcrProvider _ocrProvider;
    private readonly ISyncfusionLayoutFieldExtractor _layoutFieldExtractor;
    private readonly ILogger<SyncfusionDocumentExtractionProvider> _logger;

    public SyncfusionDocumentExtractionProvider(IOcrProvider ocrProvider, ISyncfusionLayoutFieldExtractor layoutFieldExtractor, ILogger<SyncfusionDocumentExtractionProvider>? logger = null)
    {
        _ocrProvider = ocrProvider;
        _layoutFieldExtractor = layoutFieldExtractor;
        _logger = logger ?? NullLogger<SyncfusionDocumentExtractionProvider>.Instance;
    }

    /// <summary>Each page's size as the extractor reports it (its unit for field boxes), by page number.</summary>
    private static Dictionary<int, (decimal Width, decimal Height)> PageSizes(JsonElement root)
    {
        var sizes = new Dictionary<int, (decimal Width, decimal Height)>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
        {
            return sizes;
        }

        var index = 0;
        foreach (var page in pages.EnumerateArray())
        {
            index++;
            if (page.ValueKind != JsonValueKind.Object) continue;
            var number = page.TryGetProperty("PageNumber", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var pn) ? pn : index;
            if (page.TryGetProperty("Width", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetDecimal(out var width) && width > 0
                && page.TryGetProperty("Height", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetDecimal(out var height) && height > 0)
            {
                sizes[number] = (width, height);
            }
        }

        return sizes;
    }

    /// <summary>
    /// TEMPORARY diagnosis (totals beside the insurance claim table): in the Development environment only, the extractor's raw output is
    /// written to storage/extractor-output/{DocumentId}.json under the working folder. It never runs in other environments, and a failure to
    /// write never affects extraction. Remove once the totals fix is in.
    /// </summary>
    private void SaveDiagnosticCopy(DocumentContext document, string rawJson)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var folder = Path.Combine(Directory.GetCurrentDirectory(), "storage", "extractor-output");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{document.Id}.json");
            File.WriteAllText(path, rawJson);
            _logger.LogInformation("Saved the extractor output for DocumentId={DocumentId} FileName={FileName} to {Path} (Development diagnosis)",
                document.Id, document.FileName, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save the extractor output for DocumentId={DocumentId} (Development diagnosis)", document.Id);
        }
    }

    /// <summary>
    /// Runs the data extractor on one file. The OCR engine is created here for every file, so it is disposed here too (OCRProcessor holds
    /// native resources; DataExtractor itself is not disposable).
    /// </summary>
    private static string ExtractJson(Stream input)
    {
        using var call = SyncfusionStreamCleanup.Track(); // first, so it ends after the engine is disposed
        using var ocrProcessor = new OCRProcessor
        {
            ImageEnhancementMode = OcrImageEnhancementMode.None
        };
        var extractor = new DataExtractor
        {
            EnableFormDetection = false,
            EnableTableDetection = true
        };

        extractor.OCRProcessor = ocrProcessor;
        extractor.ConfidenceThreshold = 0.2f;
        return extractor.ExtractDataAsJson(input);
    }

    /// <summary>
    /// PDF pages that are pictures of text come back from the extractor with empty boxes (it reads the text layer only); those pages are drawn
    /// as images and read again with OCR (see <see cref="ScannedPdfPages"/>). Any failure keeps the first read unchanged.
    /// </summary>
    private string ReadScannedPdfPages(DocumentContext document, string rawJson)
    {
        if (!ScannedPdfPages.IsPdf(document.ContentBytes))
        {
            return rawJson;
        }

        try
        {
            var blankPages = ScannedPdfPages.BlankTextPages(rawJson);
            if (blankPages.Count == 0)
            {
                return rawJson;
            }

            _logger.LogInformation(
                "PDF page(s) {Pages} of DocumentId={DocumentId} FileName={FileName} came back with empty text boxes (the text is a picture); reading them again as images with OCR",
                string.Join(", ", blankPages), document.Id, document.FileName);

            var reads = ScannedPdfPages.ReadAsImages(
                document.ContentBytes,
                blankPages,
                ScannedPdfPages.PageSizes(rawJson),
                ExtractJson,
                (page, ex) => _logger.LogWarning(ex, "Could not read page {Page} of DocumentId={DocumentId} as an image", page, document.Id));

            var merged = ScannedPdfPages.Merge(rawJson, reads, out var replaced);
            _logger.LogInformation("Replaced {Replaced} of {Pages} empty PDF page(s) with their OCR read for DocumentId={DocumentId}", replaced, blankPages.Count, document.Id);
            return merged;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading the empty PDF pages of DocumentId={DocumentId} as images failed; the first read is kept", document.Id);
            return rawJson;
        }
    }

    /// <summary>
    /// A page the extractor returned as one page-sized table is read from OCR lines instead (see <see cref="OcrGridPages"/>). Images only; any
    /// failure keeps the extractor's reading.
    /// </summary>
    private string ReadPageSizedTablesFromOcr(DocumentContext document, string rawJson)
    {
        if (_ocrProvider is not SyncfusionOcrProvider ocr || ScannedPdfPages.IsPdf(document.ContentBytes))
        {
            return rawJson;
        }

        try
        {
            var pages = OcrGridPages.PageSizedTablePages(rawJson);
            if (pages.Count == 0)
            {
                return rawJson;
            }

            _logger.LogInformation(
                "Page(s) {Pages} of DocumentId={DocumentId} FileName={FileName} came back as one page-sized table; reading them from OCR lines instead",
                string.Join(", ", pages), document.Id, document.FileName);
            var lines = ocr.ReadLinesAsOneBlock(document);
            var replaced = OcrGridPages.Replace(rawJson, pages, lines, out var count);
            _logger.LogInformation("Replaced {Count} page-sized table page(s) with {Lines} OCR line(s) for DocumentId={DocumentId}", count, lines.Count, document.Id);
            return replaced;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading the page-sized table pages of DocumentId={DocumentId} from OCR failed; the extractor's reading is kept", document.Id);
            return rawJson;
        }
    }

    public async Task<ExtractionResult> ProcessAsync(DocumentContext document, CancellationToken cancellationToken = default)
    {
        string failureReason;
        string? errorType = null;
        string? stackTraceId = null;
        try
        {
            using var input = new MemoryStream(document.ContentBytes, writable: false);

            var rawJson = ExtractJson(input);
            if (!string.IsNullOrWhiteSpace(rawJson))
            {
                rawJson = ReadScannedPdfPages(document, rawJson);
                rawJson = ReadPageSizedTablesFromOcr(document, rawJson);
                SaveDiagnosticCopy(document, rawJson);
                return NormalizeExtractionPayload(document, rawJson, SmartExtractionEngineName, nameof(DataExtractor));
            }

            failureReason = NoOutputReason;
            _logger.LogWarning(
                "Extraction produced no output for DocumentId={DocumentId} FileName={FileName} FileType={FileType}; using the OCR/text fallback.",
                document.Id, document.FileName, document.ContentType);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errorType = ex.GetType().Name;
            stackTraceId = Guid.NewGuid().ToString("N");
            failureReason = $"{errorType}: {ex.Message}";
            _logger.LogError(
                ex,
                "Extraction failed for DocumentId={DocumentId} FileName={FileName} FileType={FileType} ErrorType={ErrorType} ErrorMessage={ErrorMessage} StackTraceId={StackTraceId} StackTrace={StackTrace}",
                document.Id, document.FileName, document.ContentType, errorType, ex.Message, stackTraceId, ex.StackTrace);
        }

        // IDP-EX-002: OCR either reads the document or says it could not. When it cannot, the reason is added to the failure and no text is invented;
        // the result then holds only document metadata and is reported as Empty.
        string? ocrText = null;
        try
        {
            ocrText = (await _ocrProvider.ProcessAsync(document, cancellationToken)).RawText;
        }
        catch (OcrUnavailableException ex)
        {
            failureReason = $"{failureReason}; OCR unavailable: {ex.Message}";
            errorType ??= ex.GetType().Name;
        }

        var fallback = BuildFallbackExtraction(document, ocrText);
        var source = fallback.DetailedFields.Any(f => ConfidenceCalculator.IsBusinessField(f.Name)) ? ExtractionSource.OcrTextFallback : ExtractionSource.MetadataOnly;
        fallback.Metadata = ExtractionResultMetadata.Fallback(source, failureReason, errorType, stackTraceId);
        _logger.LogWarning(
            "Fallback extraction used for DocumentId={DocumentId} FileName={FileName} FileType={FileType} ExtractionSource={ExtractionSource} FailureReason={FailureReason} FieldCount={FieldCount}",
            document.Id, document.FileName, document.ContentType, source, failureReason, fallback.DetailedFields.Count);
        return fallback;
    }

    /// <summary>
    /// Schema re-match: the fields are rebuilt from the extractor's saved raw output the same way <see cref="ProcessAsync"/> builds them,
    /// so labels, table ids and engine confidence are as they were before schema matching. No OCR, no extractor run. A saved fallback
    /// result (OCR text or metadata only) has no extractor output to rebuild from, so null is returned and the document is processed in full.
    /// </summary>
    public ExtractionResult? Replay(DocumentContext document, DocumentExtraction saved)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(saved);
        if (string.IsNullOrWhiteSpace(saved.RawPayload) || saved.ResultMetadata is { IsFallback: true }
            || !string.Equals(saved.ExtractionEngine, SmartExtractionEngineName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var result = NormalizeExtractionPayload(document, saved.RawPayload, SmartExtractionEngineName, nameof(DataExtractor));
        if (result.Metadata.IsFallback || result.DetailedFields.Count == 0)
        {
            return null;
        }

        return result;
    }

    private static ExtractionResult BuildFallbackExtraction(DocumentContext document, string? ocrText)
    {
        var fields = new List<ExtractedField>();
        var isPdfOrImage = string.Equals(document.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            || (document.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false)
            || document.ContentBytes.AsSpan().StartsWith("%PDF"u8);
        var text = ocrText ?? (isPdfOrImage ? null : TryReadText(document.ContentBytes));

        if (!string.IsNullOrWhiteSpace(text))
        {
            fields.AddRange(ParseBusinessFieldsFromText(document, text, "OCRTextFallback"));
        }

        if (fields.Count == 0)
        {
            fields.Add(new ExtractedField
            {
                Name = "FileName",
                Value = document.FileName,
                Confidence = 1m,
                PageNumber = 1,
                Source = "FallbackMetadata"
            });

            fields.Add(new ExtractedField
            {
                Name = "Document Type",
                Value = (string.IsNullOrWhiteSpace(document.SourceDocumentType) ? document.ContentType : document.SourceDocumentType) ?? string.Empty,
                Confidence = 1m,
                PageNumber = 1,
                Source = SmartExtractionEngineName
            });

            fields.Add(new ExtractedField
            {
                Name = "File Size",
                Value = document.ContentLength.ToString(),
                Confidence = 1m,
                PageNumber = 1,
                Source = SmartExtractionEngineName
            });
        }

        var normalizedFields = NormalizeBusinessFields(document, fields, SmartExtractionEngineName);
        var fieldMap = ExtractedFieldNaming.ToFieldMap(normalizedFields);

        return new ExtractionResult(document.Id, SmartExtractionEngineName, fieldMap, normalizedFields)
        {
            RawJson = JsonSerializer.Serialize(normalizedFields),
            Normalized = SyncfusionNormalizedExtractionMapper.FromText(text, normalizedFields, SmartExtractionEngineName, "OCR"),
            ProcessedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private ExtractionResult NormalizeExtractionPayload(DocumentContext document, string rawPayload, string providerName, string? sourceType = null)
    {
        var fields = new List<ExtractedField>();
        ExtractionResultMetadata? unreadableOutput = null;
        try
        {
            using var doc = JsonDocument.Parse(rawPayload);
            if (_layoutFieldExtractor.CanExtract(doc.RootElement))
            {
                fields.AddRange(_layoutFieldExtractor.Extract(doc.RootElement, providerName, document.OcrResult?.Lines));
                // A field found inside a large block (or a wide table cell) gets the box of the words holding its value instead: the OCR lines of a
                // scan, or the PDF's own text layer when the document is a PDF and was not OCR'd.
                var positionedLines = document.OcrResult?.Lines is { Count: > 0 } ocrLines
                    ? ocrLines
                    : PdfTextLayerReader.Read(document.ContentBytes ?? [], _logger);
                var narrowed = OcrLineLocator.Refine(fields, positionedLines);
                if (narrowed > 0)
                {
                    _logger.LogInformation("Narrowed the highlight of {Count} field(s) to their OCR lines for DocumentId={DocumentId}", narrowed, document.Id);
                }

                // Labels the extractor cut short ("L DUE" for "TOTAL DUE") get their full words from the OCR line holding the same value.
                var repairedLabels = OcrLineFields.RepairCutLabels(fields, document.OcrResult?.Lines, PageSizes(doc.RootElement));
                // A label still ending in one letter ("PO T") was cut on a dark band the normal OCR also misreads ("POT"); the one-block OCR
                // reading reads such bands ("PO TOTAL"), so it is asked only then.
                // Column names cut to one letter ("L" for "TOTAL") are completed from the same reading.
                if ((fields.Any(OcrLineFields.LooksCut) || OcrLineFields.HasCutColumn(fields)) && _ocrProvider is SyncfusionOcrProvider oneBlock)
                {
                    var blockLines = oneBlock.ReadLinesAsOneBlock(document);
                    repairedLabels += OcrLineFields.RepairCutLabels(fields, blockLines, PageSizes(doc.RootElement), allowGaps: true);
                    repairedLabels += OcrLineFields.RepairCutColumns(fields, blockLines);
                }
                if (repairedLabels > 0)
                {
                    _logger.LogInformation("Completed {Count} label(s) the extractor cut short, from OCR, for DocumentId={DocumentId}", repairedLabels, document.Id);
                }

                // Safety net: "Label: value" lines OCR read in parts of the page the extractor skipped (e.g. totals under a table).
                var countBefore = fields.Count;
                var fromOcr = OcrLineFields.AddMissing(fields, document.OcrResult?.Lines, PageSizes(doc.RootElement), providerName);
                // An OCR-only field starts with the box of its whole line; it is narrowed to its value's words like any other field.
                if (fromOcr > 0)
                {
                    OcrLineLocator.Refine(fields.Skip(countBefore).ToList(), positionedLines);
                }

                if (fromOcr > 0)
                {
                    _logger.LogInformation("Added {Count} field(s) read only by OCR (parts of the page the extractor skipped) for DocumentId={DocumentId}", fromOcr, document.Id);
                }

                // Diagnosis: which objects the engine returned and which were read, so a document with few or no fields can be explained from the log.
                _logger.LogInformation(
                    "Extractor layout for DocumentId={DocumentId} FileName={FileName}: {FieldCount} label/value pair(s) from objects {Objects}",
                    document.Id, document.FileName, fields.Count, string.Join(", ", SyncfusionLayoutFieldExtractor.DescribeObjects(doc.RootElement)));

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug(
                        "Extractor layout details for DocumentId={DocumentId}: {Details}",
                        document.Id, string.Join(" | ", SyncfusionLayoutFieldExtractor.DescribeObjectDetails(doc.RootElement)));
                }
            }
            else
            {
                FlattenJson(doc.RootElement, fields, providerName);
            }
        }
        catch (JsonException ex)
        {
            // IDP-EX-001: the extractor answered, but not with JSON we can read. That is a failed extraction, not a real one, so it is logged
            // with the full exception and the result is flagged as a fallback instead of being passed on as normal.
            var stackTraceId = Guid.NewGuid().ToString("N");
            var errorType = ex.GetType().Name;
            _logger.LogError(
                ex,
                "Extractor output could not be read for DocumentId={DocumentId} FileName={FileName} FileType={FileType} ErrorType={ErrorType} ErrorMessage={ErrorMessage} StackTraceId={StackTraceId} StackTrace={StackTrace}",
                document.Id, document.FileName, document.ContentType, errorType, ex.Message, stackTraceId, ex.StackTrace);

            var textFields = ParseBusinessFieldsFromText(document, rawPayload, providerName);
            if (textFields.Count > 0)
            {
                fields.AddRange(textFields);
            }
            else
            {
                fields.Add(new ExtractedField
                {
                    Name = "RawResult",
                    Value = rawPayload,
                    Confidence = 1m,
                    PageNumber = 1,
                    Source = providerName
                });
            }

            unreadableOutput = ExtractionResultMetadata.Fallback(
                textFields.Count > 0 ? ExtractionSource.OcrTextFallback : ExtractionSource.MetadataOnly,
                $"{UnreadableOutputReason}: {ex.Message}",
                errorType,
                stackTraceId);
        }

        var normalizedFields = NormalizeBusinessFields(document, fields, providerName, sourceType);
        var fieldMap = ExtractedFieldNaming.ToFieldMap(normalizedFields);

        return new ExtractionResult(document.Id, providerName, fieldMap, normalizedFields)
        {
            RawJson = rawPayload,
            Normalized = SyncfusionNormalizedExtractionMapper.Map(rawPayload, normalizedFields, providerName, sourceType),
            ProcessedAtUtc = DateTimeOffset.UtcNow,
            Metadata = unreadableOutput ?? ExtractionResultMetadata.Real
        };
    }

    private static void FlattenJson(JsonElement element, IList<ExtractedField> fields, string source, string currentPath = "", int? currentPage = null)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetIntProperty(element, out var pageNumber, "PageNumber", "pageNumber", "Page", "page"))
            {
                currentPage = pageNumber;
            }

            var name = TryGetStringProperty(element, "Field", "field", "Name", "name", "Label", "label", "Title", "title");
            var value = TryGetStringProperty(element, "Value", "value", "Text", "text", "Content", "content");
            var confidence = TryGetDecimalProperty(element, 0m, "Confidence", "confidence", "Score", "score", "ConfidenceScore", "confidenceScore");

            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value))
            {
                fields.Add(new ExtractedField
                {
                    Name = name!,
                    Value = value!,
                    Confidence = confidence,
                    PageNumber = currentPage,
                    Source = source
                });
            }

            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    if (property.NameEquals("Pages") || property.NameEquals("PageObjects") || property.NameEquals("Rows") || property.NameEquals("Cells") || property.NameEquals("Content") || property.NameEquals("Style") || property.NameEquals("TableFormat") || property.NameEquals("FormObjects"))
                    {
                        FlattenJson(property.Value, fields, source, CombinePath(currentPath, property.Name), currentPage);
                        continue;
                    }

                    FlattenJson(property.Value, fields, source, CombinePath(currentPath, property.Name), currentPage);
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                FlattenJson(item, fields, source, currentPath, currentPage);
            }
        }
        else if (element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
        {
            var value = element.ToString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                fields.Add(new ExtractedField
                {
                    Name = string.IsNullOrWhiteSpace(currentPath) ? "Value" : currentPath,
                    Value = value,
                    Confidence = 1m,
                    PageNumber = currentPage,
                    Source = source
                });
            }
        }
    }

    private static string CombinePath(string path, string next)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return next;
        }

        return $"{path}.{next}";
    }

    private static bool TryGetIntProperty(JsonElement element, out int value, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
            {
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static string? TryGetStringProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String)
                {
                    var text = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
                else if (prop.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                {
                    return prop.ToString();
                }
            }
        }

        return null;
    }

    private static decimal TryGetDecimalProperty(JsonElement element, decimal defaultValue, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var value))
                {
                    return value;
                }

                if (prop.ValueKind == JsonValueKind.String && decimal.TryParse(prop.GetString(), out var parsed))
                {
                    return parsed;
                }
            }
        }

        return defaultValue;
    }

    private static string NormalizeRawText(string raw)
    {
        return raw.Trim().Trim('`');
    }

    private static string? TryReadText(byte[] bytes)
    {
        if (LooksLikeBinaryContent(bytes))
        {
            return null;
        }

        // UTF8.GetString replaces invalid bytes instead of throwing, so there is nothing to catch here.
        var text = Encoding.UTF8.GetString(bytes);
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static IReadOnlyCollection<ExtractedField> NormalizeBusinessFields(DocumentContext document, IEnumerable<ExtractedField> fields, string providerName, string? sourceType = null)
    {
        var documentCategory = ResolveDocumentCategory(document, sourceType);

        var normalized = fields
            .Select(field => new ExtractedField
            {
                Name = NormalizeBusinessFieldName(documentCategory, field.Name),
                Value = NormalizeFieldValue(field.Value),
                Confidence = field.Confidence,
                PageNumber = field.PageNumber,
                Source = string.IsNullOrWhiteSpace(field.Source) ? providerName : field.Source,
                LocationMetadata = field.LocationMetadata,
                ConfidenceSource = field.ConfidenceSource,
                SourceLabel = field.SourceLabel,
                TableId = field.TableId,
                KeyValueTableId = field.KeyValueTableId,
                LabelLocationMetadata = field.LabelLocationMetadata,
                ValueLocationMetadata = field.ValueLocationMetadata
            })
            .Where(field => !string.IsNullOrWhiteSpace(field.Name) && !string.IsNullOrWhiteSpace(field.Value))
            .ToList();

        if (normalized.Count > 0)
        {
            return normalized;
        }

        var businessFromText = ParseBusinessFieldsFromText(document, document.DisplayFileName, providerName)
            .Concat(ParseBusinessFieldsFromText(document, document.SourceDocumentType ?? document.DisplayFileName, providerName))
            .ToList();

        return businessFromText.Count > 0 ? businessFromText : normalized;
    }

    private static IReadOnlyCollection<ExtractedField> ParseBusinessFieldsFromText(DocumentContext document, string text, string source)
    {
        var fields = new List<ExtractedField>();

        // The same line reading as the extractor's text objects, so a fallback result is not worse than a real one: two boxes on one line
        // ("Contract No: NDA-2024-7756 Effective Date: 11/15/2024") are two fields, blanks and label-only values give none, wrapped values continue.
        foreach (var (pairName, pairValue) in SyncfusionLayoutFieldExtractor.ReadTextPairs(text))
        {
            var name = NormalizeFieldNameHint(pairName);
            var value = NormalizeFieldValue(pairValue);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            fields.Add(new ExtractedField
            {
                Name = NormalizeBusinessFieldName(ResolveDocumentCategory(document, null), name),
                Value = value,
                Confidence = 0.75m,
                PageNumber = 1,
                Source = source
            });
        }

        return fields;
    }

    private static string ResolveDocumentCategory(DocumentContext document, string? sourceType)
    {
        var text = (sourceType ?? document.SourceDocumentType ?? document.ClassificationResult?.DocumentType ?? document.DisplayFileName).Trim();
        return text.ToLowerInvariant();
    }

    private static string NormalizeBusinessFieldName(string documentCategory, string fieldName)
    {
        var normalized = NormalizeFieldNameHint(fieldName);

        if (documentCategory.Contains("claim", StringComparison.OrdinalIgnoreCase))
        {
            return normalized.ToLowerInvariant() switch
            {
                "claim number" => "Claim Number",
                "policy number" => "Policy Number",
                "claim date" => "Claim Date",
                "loss date" => "Claim Date",
                "customer name" => "Customer Name",
                "claimant name" => "Customer Name",
                "insured name" => "Customer Name",
                "claim amount" => "Claim Amount",
                _ => normalized
            };
        }

        if (documentCategory.Contains("invoice", StringComparison.OrdinalIgnoreCase))
        {
            return normalized.ToLowerInvariant() switch
            {
                "invoice number" => "Invoice Number",
                "invoice date" => "Invoice Date",
                "vendor name" => "Vendor Name",
                "vendor" => "Vendor Name",
                "total amount" => "Total Amount",
                "tax amount" => "Tax Amount",
                _ => normalized
            };
        }

        if (documentCategory.Contains("purchase order", StringComparison.OrdinalIgnoreCase) || documentCategory.Contains("po", StringComparison.OrdinalIgnoreCase))
        {
            return normalized.ToLowerInvariant() switch
            {
                "po number" => "PO Number",
                "purchase order number" => "PO Number",
                "supplier" => "Supplier",
                "supplier name" => "Supplier",
                "order date" => "Order Date",
                "total" => "Total",
                "total amount" => "Total",
                _ => normalized
            };
        }

        return normalized;
    }

    private static string NormalizeFieldNameHint(string fieldName)
    {
        var cleaned = fieldName.Trim().Replace('_', ' ');
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return string.Empty;
        }

        return char.ToUpperInvariant(cleaned[0]) + cleaned[1..].ToLowerInvariant();
    }

    private static string NormalizeFieldValue(string value)
    {
        return string.Join(' ', value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static bool LooksLikeBinaryContent(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return false;
        }

        var sampleLength = Math.Min(bytes.Length, 512);
        var sample = bytes.AsSpan(0, sampleLength);
        var nullCount = 0;
        var controlCount = 0;

        for (var i = 0; i < sample.Length; i++)
        {
            var current = sample[i];
            if (current == 0)
            {
                nullCount++;
            }

            if (current < 32 && current != (byte)'\r' && current != (byte)'\n' && current != (byte)'\t' && current != (byte)'\f')
            {
                controlCount++;
            }
        }

        return nullCount > 0 || controlCount > sampleLength / 5;
    }
}
