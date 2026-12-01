using BoldIdp.Domain;
using BoldIdp.Application.Processing;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application;

public sealed class MetadataBackfillOptions
{
    public const string SectionName = "Processing:MetadataBackfill";

    public bool Enabled { get; set; }

    public int BatchSize { get; set; } = 100;
}

public sealed record MetadataBackfillReport(int DocumentsScanned, int DocumentsUpdated, int DocumentsSkipped, int DocumentsFailed);

public sealed class MetadataBackfillService
{
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IClassificationEngine _classificationEngine;
    private readonly ISchemaResolver _schemaResolver;
    private readonly ITenantProvider _tenantProvider;
    private readonly IOptionsMonitor<MetadataBackfillOptions> _options;
    private readonly ILogger<MetadataBackfillService> _logger;

    public MetadataBackfillService(
        BoldIdp.Domain.IDocumentRepository documents,
        IClassificationEngine classificationEngine,
        ISchemaResolver schemaResolver,
        ITenantProvider tenantProvider,
        IOptionsMonitor<MetadataBackfillOptions> options,
        ILogger<MetadataBackfillService> logger)
    {
        _documents = documents;
        _classificationEngine = classificationEngine;
        _schemaResolver = schemaResolver;
        _tenantProvider = tenantProvider;
        _options = options;
        _logger = logger;
    }

    public async Task<MetadataBackfillReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var options = _options.CurrentValue;
        if (!options.Enabled)
        {
            _logger.LogInformation("Metadata backfill is disabled.");
            return new MetadataBackfillReport(0, 0, 0, 0);
        }

        var tenantId = _tenantProvider.GetTenantId();
        var all = (await _documents.GetAllAsync(cancellationToken))
            .Where(document => document.TenantId == tenantId)
            .Where(document => document.Status is not DocumentStatus.Uploaded and not DocumentStatus.Processing)
            .OrderBy(document => document.CreatedAt)
            .ToList();

        var scanned = 0;
        var updated = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var batch in all.Chunk(Math.Max(1, options.BatchSize)))
        {
            foreach (var document in batch)
            {
                scanned++;
                try
                {
                    if (document.ClassificationSource == nameof(ClassificationSource.ManualOverride))
                    {
                        skipped++;
                        continue;
                    }

                    if (HasRequiredMetadata(document))
                    {
                        skipped++;
                        continue;
                    }

                    ApplyBackfill(document);
                    await _documents.UpsertAsync(document, cancellationToken);
                    updated++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    _logger.LogError(ex, "Metadata backfill failed for DocumentId={DocumentId}", document.Id);
                }
            }
        }

        _logger.LogInformation("Metadata Backfill Executed: DocumentsScanned={Scanned} DocumentsUpdated={Updated} DocumentsSkipped={Skipped} DocumentsFailed={Failed}", scanned, updated, skipped, failed);
        return new MetadataBackfillReport(scanned, updated, skipped, failed);
    }

    private void ApplyBackfill(DocumentContext document)
    {
        var classification = document.ClassificationResult;
        if (classification is null && document.ExtractionResult is not null)
        {
            classification = _classificationEngine.Classify(ToNormalized(document.ExtractionResult));
            document.ClassificationResult ??= classification;
        }

        if (classification is not null && string.IsNullOrWhiteSpace(document.DocumentType))
        {
            document.DocumentType = classification.DocumentType;
        }

        if (document.ClassificationConfidence is null && classification is not null)
        {
            document.ClassificationConfidence = classification.ClassificationConfidence > 0m ? classification.ClassificationConfidence : classification.ConfidenceScore;
        }

        if (string.IsNullOrWhiteSpace(document.DocumentType))
        {
            document.DocumentType = "Unknown";
        }

        if (string.IsNullOrWhiteSpace(document.SchemaName) || string.IsNullOrWhiteSpace(document.SchemaVersion))
        {
            var schema = _schemaResolver.Resolve(document.DocumentType);
            document.SchemaName ??= schema.SchemaName;
            document.SchemaVersion ??= schema.SchemaVersion.ToString();
            document.SchemaSource ??= schema.SchemaSource.ToString();
        }

        if (classification is not null)
        {
            classification.DocumentType = document.DocumentType ?? string.Empty;
            classification.ConfidenceScore = document.ClassificationConfidence ?? classification.ConfidenceScore;
            classification.ClassificationConfidence = document.ClassificationConfidence ?? classification.ClassificationConfidence;
            classification.MatchedSchema = document.SchemaName ?? classification.MatchedSchema;
            classification.ClassificationSource = ClassificationSource.Backfill;
            document.ClassificationTimestamp ??= classification.ClassifiedAtUtc;
        }
        else
        {
            document.ClassificationTimestamp ??= DateTimeOffset.UtcNow;
        }

        document.ClassificationSource = nameof(ClassificationSource.Backfill);
    }

    private static NormalizedExtractionResult ToNormalized(ExtractionResult extraction)
    {
        var fields = extraction.DetailedFields.Select(field => new NormalizedField(field.Name, field.Value, field.Confidence, field.PageNumber));
        return new NormalizedExtractionResult(extraction.RawJson, fields, null, null, new NormalizedMetadata(extraction.ProviderName, extraction.ProviderName, 0, null));
    }

    private static bool HasRequiredMetadata(DocumentContext document)
        => !string.IsNullOrWhiteSpace(document.DocumentType)
        && document.ClassificationConfidence is not null
        && !string.IsNullOrWhiteSpace(document.SchemaName)
        && !string.IsNullOrWhiteSpace(document.SchemaVersion);
}

public sealed class MetadataBackfillHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MetadataBackfillHostedService> _logger;

    public MetadataBackfillHostedService(IServiceScopeFactory scopes, ILogger<MetadataBackfillHostedService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<MetadataBackfillService>().RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Metadata backfill at startup failed.");
        }
    }
}
