using BoldIdp.Application.Abstractions.Repositories;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.SharedKernel;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Exports;

/// <summary>Reasons recorded on an ExportJob that is created as FailedPermanent (S-009A §5). No failure is silent.</summary>
public static class ExportFailureReasons
{
    public const string MappingMissing = "MappingMissing";
    public const string DestinationMissing = "DestinationMissing";
    public const string ConfigurationInvalid = "ConfigurationInvalid";
    public const string MappingValidationFailure = "MappingValidationFailure";
    public const string PayloadGenerationFailure = "PayloadGenerationFailure";
    /// <summary>The package blocks export on validation failure and an error rule still fails without an approved override.</summary>
    public const string ValidationFailed = "ValidationFailed";
}

/// <summary>
/// Reacts to the existing <see cref="ReviewCompleted"/> event (no new event type). Resolves the export mapping and destination from
/// the document's schema package, snapshots the outbound payload and creates the ExportJob. Single tenant: the event's tenant is
/// only used to read the review through the existing repository contract and is never stored on the job.
/// ExportMappingId and DestinationId are "{PackageId}:{Destination}"; ExportMappingVersion is the package version.
/// </summary>
public sealed class CreateExportJobHandler
{
    private readonly IExportJobRepository _jobs;
    private readonly IReviewRepository _reviews;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IExportMappingResolver _resolver;
    private readonly IPayloadBuilder _payloads;
    private readonly TimeProvider _time;
    private readonly ILogger<CreateExportJobHandler> _logger;
    private readonly IIntegrationDestinationRepository? _destinations;
    private readonly IReviewAuditRepository? _audit;
    private static readonly Guid DefaultTenantId = new("00000000-0000-0000-0000-000000000001");

    public CreateExportJobHandler(IExportJobRepository jobs, IReviewRepository reviews, BoldIdp.Domain.IDocumentRepository documents, IExportMappingResolver resolver, IPayloadBuilder payloads, ILogger<CreateExportJobHandler> logger, TimeProvider? time = null, IIntegrationDestinationRepository? destinations = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null, IReviewAuditRepository? audit = null)
    {
        _audit = audit;
        _versions = versions;
        _destinations = destinations;
        _jobs = jobs;
        _reviews = reviews;
        _documents = documents;
        _resolver = resolver;
        _payloads = payloads;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<ExportJob?> HandleAsync(ReviewCompleted completed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(completed);
        var correlationId = completed.CorrelationId is { Length: > 0 } fromEvent ? fromEvent : CorrelationContext.Current is { Length: > 0 } c ? c : Guid.NewGuid().ToString("N");

        // Every saved destination gets an export, paused ones too: theirs waits (Pending) and goes out when the destination is resumed.
        // Only when no destination is saved at all does the schema package's own API mapping apply.
        var saved = _destinations is null
            ? []
            : (await _destinations.GetAllByTenantAsync(DefaultTenantId, cancellationToken)).OrderBy(d => d.CreatedAtUtc).ToList();
        if (saved.Count > 0)
        {
            return await CreateForSavedDestinationsAsync(completed, saved, correlationId, cancellationToken);
        }

        // Idempotency: a document gets one export job per review completion; a replayed event must not duplicate it.
        var existing = await _jobs.GetByDocumentAsync(completed.DocumentId, cancellationToken);
        if (existing.Count > 0)
        {
            _logger.LogInformation("ExportJob already exists for DocumentId={DocumentId}; ReviewCompleted ignored.", completed.DocumentId);
            return existing.First();
        }

        var now = _time.GetUtcNow();
        var createdBy = completed.ActorId?.ToString() ?? "system";
        var document = await _documents.GetByIdAsync(completed.DocumentId, cancellationToken);
        var schemaName = document?.SchemaName;

        var resolution = await _resolver.ResolveAsync(schemaName, cancellationToken);
        var review = await _reviews.GetAsync(completed.TenantId, completed.ReviewId, cancellationToken);
        if (resolution.Package is { } checkedPackage && review?.ApprovedData is not null && await ValidationBlocksAsync(review, checkedPackage, cancellationToken))
        {
            return await FailAsync(completed.DocumentId, schemaName, resolution.MappingId, resolution.MappingVersion, resolution.DestinationId, correlationId, ExportFailureReasons.ValidationFailed, createdBy, now, cancellationToken);
        }

        if (HasNoDestination(resolution))
        {
            LogNoDestination(completed.DocumentId);
            return null;
        }

        if (!resolution.IsValid)
        {
            return await FailAsync(completed.DocumentId, schemaName, resolution.MappingId, resolution.MappingVersion, resolution.DestinationId, correlationId, MapReason(resolution.FailureCode), createdBy, now, cancellationToken);
        }

        var mappingId = resolution.MappingId!;
        var mappingVersion = resolution.MappingVersion!;
        var destinationId = resolution.DestinationId!;

        // FR-7D.5: the payload is shaped like the schema; tables, lists and groups keep their rows and items.
        // Schema edits apply to every review, so shape and mapping come from the current package.
        var schemaDef = resolution.Package!.Schema;
        var values = review?.ApprovedData?.Fields is { } approved ? StructuredPayload.Build(schemaDef, BestOnly(approved, review.OriginalFields, schemaDef)) : null;
        if (values is null)
        {
            return await FailAsync(completed.DocumentId, schemaName, mappingId, mappingVersion, destinationId, correlationId, ExportFailureReasons.PayloadGenerationFailure, createdBy, now, cancellationToken);
        }

        var built = _payloads.Build(resolution.Mapping!, values);
        if (!built.Success)
        {
            return await FailAsync(completed.DocumentId, schemaName, mappingId, mappingVersion, destinationId, correlationId, ExportFailureReasons.MappingValidationFailure, createdBy, now, cancellationToken);
        }

        var job = ExportJob.CreatePending(completed.DocumentId, resolution.Package!.SchemaName, mappingId, mappingVersion, destinationId, correlationId, built.Snapshot, built.Hash, createdBy, now);
        await _jobs.SaveAsync(job, cancellationToken);
        _logger.LogInformation("ExportJob created JobId={JobId} DocumentId={DocumentId} CorrelationId={CorrelationId}", job.Id, job.DocumentId, correlationId);
        return job;
    }

    /// <summary>
    /// Creates export jobs for an auto-approved document that has no review record.
    /// Uses the document's extracted fields directly, shaped by its schema package.
    /// </summary>
    public async Task<ExportJob?> HandleAutoApprovedAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var correlationId = CorrelationContext.Current is { Length: > 0 } c ? c : Guid.NewGuid().ToString("N");
        var now = _time.GetUtcNow();
        const string createdBy = "system:auto-approval";

        // Paused destinations get an export too: it waits (Pending) and goes out when the destination is resumed.
        var saved = _destinations is null
            ? []
            : (await _destinations.GetAllByTenantAsync(DefaultTenantId, cancellationToken)).OrderBy(d => d.CreatedAtUtc).ToList();

        var existing = await _jobs.GetByDocumentAsync(documentId, cancellationToken);
        var document = await _documents.GetByIdAsync(documentId, cancellationToken);
        var schemaName = string.IsNullOrWhiteSpace(document?.SchemaName) ? "Unspecified" : document!.SchemaName!;
        var extractedFields = ApprovedDocuments.AutoApprovedFields(document);

        if (saved.Count > 0)
        {
            var resolution = await _resolver.ResolveAsync(document?.SchemaName, cancellationToken);
            if (resolution.Package is not { } package)
            {
                return await FailAsync(documentId, schemaName, null, null, null, correlationId, ExportFailureReasons.PayloadGenerationFailure, createdBy, now, cancellationToken);
            }

            var snapshot = StructuredPayload.Serialize(StructuredPayload.Build(package.Schema, BestOnly(extractedFields, extractedFields, package.Schema)));
            var hash = StructuredPayload.Hash(snapshot);
            ExportJob? first = existing.FirstOrDefault();
            foreach (var destination in saved)
            {
                var id = destination.Id.ToString();
                var already = existing.FirstOrDefault(j => j.DestinationId == id);
                if (already is not null)
                {
                    first ??= already;
                    continue;
                }

                var job = ExportJob.CreatePending(documentId, schemaName, $"destination:{id}", "1", id, correlationId, snapshot, hash, createdBy, now,
                    BoldIdp.Application.Integrations.ExportMappingSnapshot.Take(destination.DestinationType, destination.ConfigurationJson, schemaName, package.Schema));
                await _jobs.SaveAsync(job, cancellationToken);
                _logger.LogInformation("ExportJob created for auto-approved DocumentId={DocumentId} JobId={JobId} DestinationId={DestinationId} CorrelationId={CorrelationId}", documentId, job.Id, id, correlationId);
                first ??= job;
            }

            return first;
        }

        if (existing.Count > 0)
        {
            _logger.LogInformation("ExportJob already exists for DocumentId={DocumentId}; auto-approval export skipped.", documentId);
            return existing.First();
        }

        var legacyResolution = await _resolver.ResolveAsync(document?.SchemaName, cancellationToken);
        if (HasNoDestination(legacyResolution))
        {
            LogNoDestination(documentId);
            return null;
        }

        if (!legacyResolution.IsValid)
        {
            return await FailAsync(documentId, schemaName, legacyResolution.MappingId, legacyResolution.MappingVersion, legacyResolution.DestinationId, correlationId, MapReason(legacyResolution.FailureCode), createdBy, now, cancellationToken);
        }

        var schemaDef = legacyResolution.Package!.Schema;
        var values = StructuredPayload.Build(schemaDef, BestOnly(extractedFields, extractedFields, schemaDef));
        var built = _payloads.Build(legacyResolution.Mapping!, values);
        if (!built.Success)
        {
            return await FailAsync(documentId, schemaName, legacyResolution.MappingId!, legacyResolution.MappingVersion!, legacyResolution.DestinationId!, correlationId, ExportFailureReasons.MappingValidationFailure, createdBy, now, cancellationToken);
        }

        var exportJob = ExportJob.CreatePending(documentId, legacyResolution.Package.SchemaName, legacyResolution.MappingId!, legacyResolution.MappingVersion!, legacyResolution.DestinationId!, correlationId, built.Snapshot, built.Hash, createdBy, now);
        await _jobs.SaveAsync(exportJob, cancellationToken);
        _logger.LogInformation("ExportJob created for auto-approved DocumentId={DocumentId} JobId={JobId} CorrelationId={CorrelationId}", documentId, exportJob.Id, correlationId);
        return exportJob;
    }

    /// <summary>
    /// One job per saved destination (a paused one's waits), each with the approved fields shaped like the document's schema (FR-7D.5).
    /// A destination that already has a job for this document is skipped, so a replayed event never duplicates a delivery.
    /// </summary>
    private async Task<ExportJob?> CreateForSavedDestinationsAsync(ReviewCompleted completed, IReadOnlyList<IntegrationDestination> destinations, string correlationId, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var createdBy = completed.ActorId?.ToString() ?? "system";
        var existing = await _jobs.GetByDocumentAsync(completed.DocumentId, cancellationToken);
        var document = await _documents.GetByIdAsync(completed.DocumentId, cancellationToken);
        var schemaName = string.IsNullOrWhiteSpace(document?.SchemaName) ? "Unspecified" : document!.SchemaName!;

        var review = await _reviews.GetAsync(completed.TenantId, completed.ReviewId, cancellationToken);
        if (review?.ApprovedData is null)
        {
            return await FailAsync(completed.DocumentId, schemaName, null, null, null, correlationId, ExportFailureReasons.PayloadGenerationFailure, createdBy, now, cancellationToken);
        }

        // FR-7D.5: the payload is shaped like the document's schema. Without a schema package there is no shape to follow and the
        // document cannot be exported.
        // Schema edits apply to every review, so the current package is used; the pinned copy only if the package is gone.
        var package = (await _resolver.ResolveAsync(document?.SchemaName, cancellationToken)).Package ?? await PinnedAsync(review, cancellationToken);
        if (package is null)
        {
            return await FailAsync(completed.DocumentId, schemaName, null, null, null, correlationId, ExportFailureReasons.PayloadGenerationFailure, createdBy, now, cancellationToken);
        }

        if (await ValidationBlocksAsync(review, package, cancellationToken))
        {
            return await FailAsync(completed.DocumentId, schemaName, null, null, null, correlationId, ExportFailureReasons.ValidationFailed, createdBy, now, cancellationToken);
        }

        var snapshot = StructuredPayload.Serialize(StructuredPayload.Build(package.Schema, BestOnly(review.ApprovedData.Fields, review.OriginalFields, package.Schema)));
        var hash = StructuredPayload.Hash(snapshot);
        ExportJob? first = existing.FirstOrDefault();
        foreach (var destination in destinations)
        {
            var id = destination.Id.ToString();
            var already = existing.FirstOrDefault(j => j.DestinationId == id);
            if (already is not null)
            {
                first ??= already;
                continue;
            }

            var job = ExportJob.CreatePending(completed.DocumentId, schemaName, $"destination:{id}", "1", id, correlationId, snapshot, hash, createdBy, now,
                    BoldIdp.Application.Integrations.ExportMappingSnapshot.Take(destination.DestinationType, destination.ConfigurationJson, schemaName, package.Schema));
            await _jobs.SaveAsync(job, cancellationToken);
            _logger.LogInformation("ExportJob created JobId={JobId} DocumentId={DocumentId} DestinationId={DestinationId} CorrelationId={CorrelationId}", job.Id, job.DocumentId, id, correlationId);
            first ??= job;
        }

        return first;
    }

    /// <summary>
    /// Manual retry of an export that has no payload (it failed before one was built, e.g. no destination was available): the export
    /// is built again from the document's approved review, for the destinations saved now. Returns the new export (its failure if it
    /// failed again), or null when no new export was created.
    /// </summary>
    public Task<ExportJob?> RebuildAsync(ExportJob failed, string? requestedBy, CancellationToken cancellationToken = default) =>
        ExportApprovedAsync(failed.DocumentId, failed.CorrelationId, requestedBy, cancellationToken);

    /// <summary>
    /// Exports an approved document to every destination saved now that does not have it yet, e.g. one approved before the first
    /// destination was saved. Returns a new export (its failure if it failed), or null when no new export was created.
    /// </summary>
    public async Task<ExportJob?> ExportApprovedAsync(Guid documentId, string? correlationId, string? requestedBy, CancellationToken cancellationToken = default)
    {
        var document = await _documents.GetByIdAsync(documentId, cancellationToken)
            ?? throw new ExportStateException("The document of this export no longer exists.");
        var before = (await _jobs.GetByDocumentAsync(documentId, cancellationToken)).Select(j => j.Id).ToHashSet();
        // Reviews are kept under the default tenant even when the document came in under another one: look in both.
        var reviews = new List<Review>();
        foreach (var tenant in new HashSet<Guid> { BoldIdp.Application.TenantGuard.EnsureTenant(document.TenantId), BoldIdp.Application.DefaultTenant.Id })
            reviews.AddRange(await _reviews.GetByDocumentIdAsync(tenant, documentId, cancellationToken));
        var approved = reviews.Where(r => r.ApprovedData is not null).OrderByDescending(r => r.ApprovedAt ?? r.UpdatedAt).FirstOrDefault();
        if (approved is null)
        {
            // An auto-approved document is completed without a review: rebuild it from its extracted fields, as the first export was.
            if (document.Status == BoldIdp.Domain.DocumentStatus.Completed && document.AuditTrail.Any(e => e.Action == BoldIdp.Domain.HistoryEventTypes.AutoApproved))
            {
                await HandleAutoApprovedAsync(documentId, cancellationToken);
                return await NewExportAsync();
            }

            throw new ExportStateException("The document has no approved review to export.");
        }
        var actor = Guid.TryParse(requestedBy, out var by) ? by : Guid.Empty;
        await HandleAsync(new ReviewCompleted(approved.Id, approved.TenantId, actor, documentId, DateTime.UtcNow) { CorrelationId = correlationId }, cancellationToken);
        return await NewExportAsync();

        async Task<ExportJob?> NewExportAsync() =>
            (await _jobs.GetByDocumentAsync(documentId, cancellationToken)).FirstOrDefault(j => !before.Contains(j.Id));
    }

    // "Block export when validation fails" applies only to failures nobody accepted: an override approval acknowledges them, so export proceeds.
    private async Task<bool> ValidationBlocksAsync(Review review, BoldIdp.Domain.SchemaPackages.SchemaPackage package, CancellationToken cancellationToken)
    {
        if (!package.ReviewSettings.BlockExportOnValidationFailure) return false;
        var failing = BoldIdp.Application.Reviews.Workspace.ReviewRuleCheck.Issues(package, review.ApprovedData!.Fields, review.OriginalFields)
            .Any(i => i.Severity == "error");
        return failing && !await BoldIdp.Application.Reviews.Workspace.ReviewRuleCheck.OverriddenAsync(_audit, review, cancellationToken);
    }

    // No destination is saved and the schema package has no API mapping of its own: there is nowhere to send the document. That is
    // a normal setup (the data is read through the API), not a failure, so no export is created and the document is NotExported.
    private static bool HasNoDestination(ExportMappingResolution resolution) =>
        resolution.FailureCode is ExportMappingIssueCodes.MappingMissing or ExportMappingIssueCodes.DestinationMissing;

    private void LogNoDestination(Guid documentId) =>
        _logger.LogInformation("No destination is set up; DocumentId={DocumentId} is not exported.", documentId);

    private static string MapReason(string? code) => code switch
    {
        ExportMappingIssueCodes.MappingMissing => ExportFailureReasons.MappingMissing,
        ExportMappingIssueCodes.DestinationMissing => ExportFailureReasons.DestinationMissing,
        ExportMappingIssueCodes.ConfigurationInvalid => ExportFailureReasons.ConfigurationInvalid,
        _ => ExportFailureReasons.MappingValidationFailure
    };

    private async Task<ExportJob> FailAsync(Guid documentId, string? schemaId, string? mappingId, string? mappingVersion, string? destinationId, string correlationId, string reason, string createdBy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = ExportJob.CreateFailedPermanent(documentId, schemaId, mappingId, mappingVersion, destinationId, correlationId, reason, createdBy, now);
        await _jobs.SaveAsync(job, cancellationToken);
        _logger.LogWarning("ExportJob created as FailedPermanent JobId={JobId} DocumentId={DocumentId} Reason={Reason} CorrelationId={CorrelationId}", job.Id, documentId, reason, correlationId);
        return job;
    }

    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;

    private async Task<BoldIdp.Domain.SchemaPackages.SchemaPackage?> PinnedAsync(BoldIdp.Domain.Reviews.Review review, CancellationToken cancellationToken) =>
        _versions is not null && await _versions.GetPinAsync(review.Id, cancellationToken) is { } pin
            ? await _versions.GetAsync(pin.PackageId, pin.Version, cancellationToken)
            : null;

    // REQ-1: only a single-value field's best value is exported; candidates are judged on the original extraction, so a reviewer's
    // edit never changes which value wins.
    private static IReadOnlyList<BoldIdp.Domain.DocumentExtractionField> BestOnly(IReadOnlyList<BoldIdp.Domain.DocumentExtractionField> approved,
        IReadOnlyList<BoldIdp.Domain.DocumentExtractionField> originals, BoldIdp.Domain.SchemaPackages.SchemaDefinition schema)
    {
        var candidates = BoldIdp.Application.Reviews.Workspace.BestValue.LosingIds(originals, schema);
        return approved.Where(f => !candidates.Contains(f.Id)).ToList();
    }

}
