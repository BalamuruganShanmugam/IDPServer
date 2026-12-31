using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Reviews.Creation;

public enum ReviewRecordOutcome
{
    Created = 0,
    AlreadyExists = 1,
    Skipped = 2,
    NotRequired = 3
}

/// <summary>
/// Guarantees that a document in <c>ReviewRequired</c> has a Review record (the Review domain is the source of truth for review state).
/// Idempotent: an active (NeedsReview/InReview) review for the same document is never duplicated.
/// </summary>
public interface IReviewRecordService
{
    Task<ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pipeline overload: with <paramref name="forceReview"/> false the schema/threshold evaluation decides, and
    /// <see cref="ReviewRecordOutcome.NotRequired"/> means the document is ready without a review (S-00DS).
    /// </summary>
    Task<ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, bool forceReview, CancellationToken cancellationToken = default) =>
        EnsureReviewAsync(document, cancellationToken);
}

public sealed class ReviewRecordService : IReviewRecordService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReviewRecordService> _logger;

    public ReviewRecordService(IServiceScopeFactory scopes, ILogger<ReviewRecordService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public Task<ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, CancellationToken cancellationToken = default) =>
        EnsureReviewAsync(document, true, cancellationToken);

    public async Task<ReviewRecordOutcome> EnsureReviewAsync(DocumentContext document, bool forceReview, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ExtractionResult is null)
        {
            _logger.LogWarning("Review record skipped for DocumentId={DocumentId}: no extraction result.", document.Id);
            return ReviewRecordOutcome.Skipped;
        }

        document.TenantId = TenantGuard.EnsureTenant(document.TenantId);

        using var scope = _scopes.CreateScope();
        var reviews = scope.ServiceProvider.GetRequiredService<IReviewRepository>();
        var existing = await reviews.HasActiveForDocumentAsync(document.TenantId, document.Id, cancellationToken);
        if (existing)
        {
            _logger.LogInformation("Review Already Exists for DocumentId={DocumentId}", document.Id);
            return ReviewRecordOutcome.AlreadyExists;
        }

        var (violations, manualReview) = await ValidateAsync(scope.ServiceProvider, document, cancellationToken);
        var result = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new CreateReviewCommand(ToEvent(document, forceReview || manualReview, violations)), cancellationToken);
        if (result.Outcome == CreateReviewOutcome.NoReviewRequired)
        {
            return ReviewRecordOutcome.NotRequired;
        }

        if (result.Outcome == CreateReviewOutcome.Created)
        {
            _logger.LogInformation("Review Record Created ReviewId={ReviewId} DocumentId={DocumentId}", result.ReviewId, document.Id);
            return ReviewRecordOutcome.Created;
        }

        _logger.LogInformation("Review Already Exists for DocumentId={DocumentId} (extraction-level duplicate)", document.Id);
        return ReviewRecordOutcome.AlreadyExists;
    }

    // Runs the stored validation rules of the document's schema package against the extracted fields. The package is looked up in the
    // registry by schema name; with no package, no rules or no extraction there is nothing to enforce.
    private static async Task<(IReadOnlyList<ValidationViolation> Violations, bool RequireManualReview)> ValidateAsync(
        IServiceProvider services, DocumentContext document, CancellationToken cancellationToken)
    {
        var packages = services.GetService<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository>();
        if (packages is null || string.IsNullOrWhiteSpace(document.SchemaName) || document.ExtractionResult is null)
        {
            return ([], false);
        }

        var record = (await packages.ListAsync(false, cancellationToken))
            .FirstOrDefault(r => r.Package.Enabled && string.Equals(r.Package.SchemaName, document.SchemaName, StringComparison.OrdinalIgnoreCase));
        if (record is null)
        {
            return ([], false);
        }

        var inputs = document.ExtractionResult.DetailedFields
            .Select(f => new ValidationFieldInput(f.Name, f.Value, Normalize(f.Confidence)))
            .ToArray();
        var violations = BoldIdp.Application.SchemaPackages.ValidationRuleEngine.Evaluate(record.Package.ValidationRules, inputs, record.Package.Schema);
        return (violations, record.Package.ReviewSettings.RequireManualReview);
    }

    // The document pipeline has already decided that review is required, so ManualReviewRequired guarantees a record
    // even when schema/threshold evaluation finds no other reason (it is primary only when it is the sole reason).
    private static ExtractionCompletedEvent ToEvent(DocumentContext document, bool forceReview, IReadOnlyList<ValidationViolation> violations)
    {
        // Only Error-severity violations count; warnings and info never force a review.
        var failed = violations.Where(v => v.Severity == BoldIdp.Domain.SchemaPackages.ValidationSeverity.Error).ToArray();
        var failedKeys = failed.Select(v => BoldIdp.Application.SchemaPackages.ValidationRuleEngine.Key(v.FieldName)).ToHashSet();
        var extraction = document.ExtractionResult!;
        var fields = extraction.DetailedFields.Select(f =>
        {
            var confidence = Normalize(f.Confidence);
            return new ExtractedFieldDto
            {
                FieldId = f.Id,
                FieldName = f.Name,
                FieldValue = f.Value,
                Confidence = (double)confidence,
                PageNumber = f.PageNumber ?? 0,
                Source = f.Source,
                ValidationStatus = string.IsNullOrEmpty(f.Value) ? nameof(FieldValidationStatus.Missing)
                    : confidence >= 0.80m && !failedKeys.Contains(BoldIdp.Application.SchemaPackages.ValidationRuleEngine.Key(f.Name))
                        ? nameof(FieldValidationStatus.Validated) : nameof(FieldValidationStatus.NeedsReview),
                LocationMetadata = ParseLocation(f.LocationMetadata),
                SourceLabel = f.SourceLabel
            };
        }).ToArray();

        var classification = document.ClassificationResult;
        return new ExtractionCompletedEvent(
            document.TenantId,
            document.Id,
            extraction.Id,
            string.IsNullOrWhiteSpace(classification?.DocumentType) ? "Unknown" : classification!.DocumentType,
            document.SchemaName,
            document.SchemaVersion,
            Normalize(classification?.ConfidenceScore ?? 0m),
            fields,
            failed.Select(v => new ValidationErrorDto(v.FieldName, v.Message, v.Code)).ToArray(),
            forceReview,
            DateTime.UtcNow,
            classification?.SchemaReview is not null and not SchemaReviewReason.PickedByPerson);
    }

    private static decimal Normalize(decimal value) => ConfidenceCalculator.Normalize(value);

    private static LocationMetadata? ParseLocation(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LocationMetadata>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record ReviewBackfillReport(int DocumentsScanned, int OrphansFound, int ReviewsCreated, int ReviewsSkipped, int Failures);

/// <summary>Creates Review records for existing <c>ReviewRequired</c> documents that have none (ReviewBackfillJob).</summary>
public sealed class ReviewBackfillService
{
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IReviewRecordService _records;
    private readonly IReviewRepository _reviews;
    private readonly ILogger<ReviewBackfillService> _logger;

    public ReviewBackfillService(BoldIdp.Domain.IDocumentRepository documents, IReviewRecordService records, IReviewRepository reviews, ILogger<ReviewBackfillService> logger)
    {
        _documents = documents;
        _records = records;
        _reviews = reviews;
        _logger = logger;
    }

    public async Task<ReviewBackfillReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var all = await _documents.GetAllAsync(cancellationToken);

        // TEMPORARY (ST-011/012): move documents with an empty or legacy tenant to the default tenant so they appear in the queue.
        // Remove when SDK-015 Multi-Tenant Framework is implemented.
        var repaired = 0;
        foreach (var legacy in all.Where(d => d.TenantId != DefaultTenant.Id))
        {
            legacy.TenantId = DefaultTenant.Id;
            await _documents.UpsertAsync(legacy, cancellationToken);
            repaired++;
        }

        if (repaired > 0)
        {
            _logger.LogWarning("Tenant repair moved {Count} documents to the default tenant.", repaired);
        }

        // Idempotent history backfill: add only the lifecycle entries a document's state proves but its trail lacks.
        var historyBackfilled = 0;
        foreach (var doc in all)
        {
            var actions = doc.AuditTrail.Select(a => a.Action.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
            var added = false;
            void Ensure(string action, bool needed)
            {
                if (needed && !actions.Contains(action))
                {
                    doc.AddAudit(action, "system:backfill");
                    actions.Add(action);
                    added = true;
                }
            }

            Ensure("DocumentRegistered", true);
            Ensure("ProcessingStarted", doc.Status != DocumentStatus.Uploaded);
            Ensure("ExtractionCompleted", doc.ExtractionResult is not null);
            Ensure("ReviewRequired", doc.Status == DocumentStatus.ReviewRequired);
            Ensure("ReviewApproved", doc.CurrentStage == BoldIdp.Domain.ProcessingStage.Approved);
            if (added)
            {
                await _documents.UpsertAsync(doc, cancellationToken);
                historyBackfilled++;
            }
        }

        if (historyBackfilled > 0)
        {
            _logger.LogWarning("History backfill added missing lifecycle entries to {Count} documents.", historyBackfilled);
        }

        // S-00DS reconciliation: an active review means the document must be ReviewRequired. Idempotent: documents already in
        // that state are untouched. Reviews pointing at a missing document are reported, never deleted.
        var statusReconciled = 0;
        var orphanReviews = 0;
        var byId = all.ToDictionary(d => d.Id);
        foreach (var review in await _reviews.ListAsync(DefaultTenant.Id, null, cancellationToken))
        {
            if (!byId.TryGetValue(review.DocumentId, out var owner))
            {
                orphanReviews++;
                _logger.LogWarning("Orphan review detected: ReviewId={ReviewId} references missing DocumentId={DocumentId}", review.Id, review.DocumentId);
                continue;
            }

            if (review.ReviewStatus is BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview
                && owner.Status != DocumentStatus.ReviewRequired)
            {
                var previous = owner.Status;
                if (!owner.CanTransitionTo(DocumentStatus.ReviewRequired))
                {
                    // Invalid existing state: logged, never coerced (S005R FR-1.3).
                    _logger.LogWarning("Lifecycle mismatch not corrected: DocumentId={DocumentId} Status={Status} has an active review but {Status} -> ReviewRequired is not allowed.", owner.Id, previous, previous);
                    continue;
                }

                try
                {
                    owner.TransitionTo(DocumentStatus.ReviewRequired);
                }
                catch (DocumentLifecycleException ex)
                {
                    _logger.LogWarning(ex, "Lifecycle mismatch not corrected: DocumentId={DocumentId} Status={Status}.", owner.Id, previous);
                    continue;
                }
                owner.AddAudit(HistoryEventTypes.ReviewRequired, "system:reconcile", metadata: new Dictionary<string, string> { ["previousStatus"] = previous.ToString() });
                await _documents.UpsertAsync(owner, cancellationToken);
                statusReconciled++;
            }
        }

        if (statusReconciled > 0 || orphanReviews > 0)
        {
            _logger.LogWarning("Lifecycle reconciliation: StatusCorrected={Corrected} OrphanReviews={Orphans}", statusReconciled, orphanReviews);
        }

        int orphans = 0, created = 0, skipped = 0, failures = 0;
        foreach (var document in all.Where(d => d.Status == DocumentStatus.ReviewRequired))
        {
            var has = await _reviews.HasActiveForDocumentAsync(document.TenantId, document.Id, cancellationToken);
            if (has)
            {
                skipped++;
                continue;
            }

            orphans++;
            try
            {
                if (await _records.EnsureReviewAsync(document, cancellationToken) == ReviewRecordOutcome.Created)
                {
                    created++;
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures++;
                _logger.LogError(ex, "Review backfill failed for DocumentId={DocumentId}", document.Id);
            }
        }

        var report = new ReviewBackfillReport(all.Count, orphans, created, skipped, failures);
        _logger.LogInformation(
            "Review Backfill Executed: DocumentsScanned={Scanned} OrphansFound={Orphans} ReviewsCreated={Created} ReviewsSkipped={Skipped} Failures={Failures}",
            report.DocumentsScanned, report.OrphansFound, report.ReviewsCreated, report.ReviewsSkipped, report.Failures);
        return report;
    }
}

/// <summary>Runs the backfill once at startup so documents already in ReviewRequired become visible in the queue.</summary>
public sealed class ReviewBackfillHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReviewBackfillHostedService> _logger;

    public ReviewBackfillHostedService(IServiceScopeFactory scopes, ILogger<ReviewBackfillHostedService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ReviewBackfillService>().RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Review backfill at startup failed.");
        }
    }
}
