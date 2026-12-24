using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using IDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.Application.Exports;

/// <summary>One approved document the destination preview offers.</summary>
public sealed record ApprovedDocument(Guid DocumentId, string FileName, string? SchemaName, DateTime? ApprovedAt);

/// <summary>The values of an approved document as an export sends them. Payload is null when the schema package is gone.</summary>
public sealed record ApprovedDocumentValues(Guid DocumentId, string? SchemaName, IReadOnlyDictionary<string, string> Fields, JsonObject? Payload);

/// <summary>
/// The approved documents and their values, for the preview of a destination. Approved by a person (the approved values) or automatically
/// (the extracted values, as their export uses). Only documents of the schemas the caller may see.
/// </summary>
public sealed class ApprovedDocuments(IDocumentRepository documents, IReviewRepository reviews, IExportMappingResolver schemas, ICallerSchemaScope? scope = null)
{
    // The newest per schema, so many documents of one schema never hide those of another.
    private const int PerSchema = 20;

    public async Task<IReadOnlyList<ApprovedDocument>> ListAsync(CancellationToken cancellationToken)
    {
        var access = await DocumentScope.ForCallerAsync(scope, cancellationToken);
        var approved = (await reviews.ListAsync(DefaultTenant.Id, ReviewStatus.Approved, cancellationToken)).GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, g => g.Max(r => r.CompletedAt));
        return (await documents.GetAllAsync(cancellationToken))
            .Where(d => DocumentViewerSecurity.HasTenantAccess(d, DefaultTenant.Id) && DocumentScope.Covers(access, d))
            .Select(d => (Document: d, Reviewed: approved.TryGetValue(d.Id, out var at), At: at ?? AutoApprovedAt(d)))
            .Where(x => x.Reviewed || x.At is not null)
            .OrderByDescending(x => x.At)
            .GroupBy(x => x.Document.SchemaName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Take(PerSchema))
            .Select(x => new ApprovedDocument(x.Document.Id, x.Document.DisplayFileName, x.Document.SchemaName, x.At))
            .OrderByDescending(d => d.ApprovedAt)
            .ToList();
    }

    /// <summary>Null when the document is unknown, not approved, or of a schema the caller may not see.</summary>
    public async Task<ApprovedDocumentValues?> GetAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await documents.GetByIdAsync(documentId, cancellationToken);
        if (document is null || !DocumentViewerSecurity.HasTenantAccess(document, DefaultTenant.Id)) return null;
        if (!DocumentScope.Covers(await DocumentScope.ForCallerAsync(scope, cancellationToken), document)) return null;

        var review = (await reviews.GetByDocumentIdAsync(DefaultTenant.Id, documentId, cancellationToken))
            .Where(r => r.ReviewStatus == ReviewStatus.Approved && r.ApprovedData is not null)
            .MaxBy(r => r.CompletedAt);
        if (review is null && AutoApprovedAt(document) is null) return null;
        var values = review?.ApprovedData?.Fields ?? AutoApprovedFields(document);
        var originals = review?.OriginalFields ?? values;

        JsonObject? payload = null;
        if ((await schemas.ResolveAsync(document.SchemaName, cancellationToken)).Package is { } package)
        {
            // The same values the export sends: the best value of each single-value field, shaped like the schema.
            var losing = Reviews.Workspace.BestValue.LosingIds(originals, package.Schema);
            payload = StructuredPayload.Build(package.Schema, values.Where(f => !losing.Contains(f.Id)).ToList());
        }

        var fields = values.GroupBy(f => f.FieldName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().FieldValue ?? string.Empty);
        return new ApprovedDocumentValues(documentId, document.SchemaName, fields, payload);
    }

    // Completed again after a reprocess: the last approval counts, and one sent back for processing or review is not completed.
    private static DateTime? AutoApprovedAt(DocumentContext document) =>
        document.Status == DocumentStatus.Completed ? document.AuditTrail.LastOrDefault(a => a.Action == HistoryEventTypes.AutoApproved)?.CreatedAtUtc.UtcDateTime : null;

    /// <summary>The values of an automatically approved document: what was extracted, in the order it was extracted.</summary>
    internal static List<DocumentExtractionField> AutoApprovedFields(DocumentContext? document) =>
        (document?.ExtractionResult?.DetailedFields ?? [])
            .Select(f => new DocumentExtractionField
            {
                Id = f.Id,
                FieldName = f.Name,
                FieldValue = f.Value,
                Confidence = f.Confidence,
                PageNumber = f.PageNumber,
                Source = f.Source,
                LocationMetadata = f.LocationMetadata,
                ConfidenceSource = f.ConfidenceSource,
                SourceLabel = f.SourceLabel
            })
            .ToList();
}
