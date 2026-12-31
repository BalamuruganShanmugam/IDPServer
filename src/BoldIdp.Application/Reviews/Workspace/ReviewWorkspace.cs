using System.Text.Json;
using System.Text.Json.Serialization;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>Lock block of the workspace (S-004R §2.2). Names are null until a user directory exists (decision D-S004R-06-01).</summary>
public sealed record ReviewWorkspaceLockDto(
    Guid LockedBy,
    string? LockedByName,
    DateTime AcquiredAt,
    DateTime ExpiresAt,
    bool IsOwnedByCaller);

public sealed record ReviewWorkspaceReviewDto(
    Guid ReviewId,
    Guid DocumentId,
    Guid ExtractionId,
    string DocumentName,
    string DocumentType,
    string? SchemaName,
    string? SchemaVersion,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] BoldIdp.Domain.Reviews.ReviewStatus ReviewStatus,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewReason ReviewReason,
    IReadOnlyList<ReviewReason> Reasons,
    Guid? AssignedTo,
    string? AssignedToName,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    ReviewWorkspaceLockDto? Lock,
    string? Notes,
    string RowVersion,
    ReviewWorkspaceDecisionDto? Approval = null,
    ReviewWorkspaceRejectionDto? Rejection = null,
    decimal? ClassificationConfidence = null,
    DateTime? AssignedAt = null,
    string? AssignedByName = null,
    string? AssignmentNotes = null);

/// <summary>Who approved, when, and with which comments. Null until the review is approved.</summary>
public sealed record ReviewWorkspaceDecisionDto(Guid ApprovedBy, DateTime ApprovedOn, string? Comments);

/// <summary>Who rejected, when, why, and with which comments. Null until the review is rejected.</summary>
public sealed record ReviewWorkspaceRejectionDto(Guid RejectedBy, DateTime RejectedOn, string? Reason, string? Comments);

public sealed record ReviewWorkspaceViewerDto(string DocumentUrl, string? ContentType, int PageCount, string CoordinateUnit, string? ServedContentType = null, string? ViewerDocumentUrl = null, bool IsConvertedToPdf = false);

/// <summary>
/// The extraction field shape (S-004R §1.2). Confidence is 0-100; IsModified is true once a reviewer changed the value.
/// SchemaPath, RowIndex and Required place the field on the package schema (<see cref="ReviewFieldStructure"/>); they are null/false
/// when the review has no enabled package or the field matches no schema field. FilledByAi is true for a value that AI filled in, also after
/// the reviewer confirmed it; a value the reviewer changed is the reviewer's.
/// </summary>
public sealed record ReviewWorkspaceFieldDto(
    Guid FieldId,
    string FieldName,
    string? FieldValue,
    decimal Confidence,
    string Source,
    int? PageNumber,
    string ValidationStatus,
    LocationMetadata? LocationMetadata,
    bool IsModified = false,
    string? ReviewState = null,
    string? SchemaPath = null,
    int? RowIndex = null,
    bool Required = false,
    string? SourceLabel = null,
    bool FilledByAi = false);

/// <summary>A field that currently blocks approval. <c>Reason</c> is NoValue or NeedsReview.</summary>
public sealed record ReviewApprovalBlockerDto(string FieldName, string Reason, bool Required);

/// <summary>
/// Server verdict on approval, computed from the persisted review state by the same rule the approve call enforces (IDP-RV-003).
/// A client shows this instead of counting fields itself, so what it displays as remaining is what approval will accept.
/// </summary>
public sealed record ReviewApprovalDto(bool CanApprove, int RemainingCount, IReadOnlyList<ReviewApprovalBlockerDto> Blockers)
{
    public static ReviewApprovalDto From(IReadOnlyList<UnresolvedRequiredField> blockers) => new(
        blockers.Count == 0,
        blockers.Count,
        blockers.Select(b => new ReviewApprovalBlockerDto(b.FieldName, ApprovalBlocker.Reason(b), b.Required)).ToList());
}

public sealed record ReviewWorkspaceResponse(
    ReviewWorkspaceReviewDto Review,
    ReviewSummaryDto Summary,
    ReviewWorkspaceViewerDto Viewer,
    IReadOnlyList<ReviewWorkspaceFieldDto> Fields,
    ReviewWorkspaceValidationDto? Validation = null,
    ReviewApprovalDto? Approval = null,
    IReadOnlyList<ReviewSchemaNodeDto>? Structure = null,
    string? PackageVersion = null,
    BoldIdp.Application.Reviews.Decisions.ReviewSchemaChoiceDto? SchemaChoice = null);

/// <summary>A stored validation rule the field fails. Severity is error, warning or info.</summary>
public sealed record ReviewWorkspaceValidationIssueDto(string FieldName, string RuleId, string Code, string Severity, string Message, string? SchemaPath = null, int? RowIndex = null, IReadOnlyList<string>? RelatedFields = null, string? Evaluation = null);

/// <summary>
/// Validation view of the review. <c>HighlightFailedFields</c> tells the UI to mark the failing fields; <c>ExportBlocked</c> is true
/// when the package blocks export on validation failure and an error-level rule fails. The server has no export step yet, so this
/// is the flag an export step must honor.
/// </summary>
public sealed record ReviewWorkspaceValidationDto(
    bool RequireManualReview,
    bool HighlightFailedFields,
    bool BlockExportOnValidationFailure,
    bool ExportBlocked,
    int IssueCount,
    IReadOnlyList<ReviewWorkspaceValidationIssueDto> Issues);

/// <summary>Read-only: does not lock, start or otherwise change the review (S-004R §2.2).</summary>
public sealed record GetReviewWorkspaceQuery(Guid TenantId, Guid? CallerId, Guid ReviewId) : IRequest<ReviewWorkspaceResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Read;
}

public sealed class GetReviewWorkspaceQueryValidator : AbstractValidator<GetReviewWorkspaceQuery>
{
    public GetReviewWorkspaceQueryValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
    }
}

public static class ReviewWorkspaceViewer
{
    /// <summary>Declared once per document (§1.2); the extraction engine emits points (decision D-S004R-06-01).</summary>
    public const string CoordinateUnit = "points";

    public static string DocumentUrl(Guid documentId) => $"/api/v1/documents/{documentId}/content";
}

public sealed class GetReviewWorkspaceQueryHandler : IRequestHandler<GetReviewWorkspaceQuery, ReviewWorkspaceResponse>
{
    private static readonly JsonSerializerOptions LocationJson = new(JsonSerializerDefaults.Web);

    private readonly ReviewTenantGuard _guard;
    private readonly BoldIdp.Application.Abstractions.Repositories.IDocumentRepository _documents;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly BoldIdp.Domain.IDocumentRepository? _contexts;
    private readonly BoldIdp.Application.Reviews.Creation.IExtractionSchemaService? _schemas;

    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;
    private readonly BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository? _audit;
    private readonly BoldIdp.Application.Identity.ITenantUserRepository? _users;

    public GetReviewWorkspaceQueryHandler(
        ReviewTenantGuard guard,
        BoldIdp.Application.Abstractions.Repositories.IDocumentRepository documents,
        BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Domain.IDocumentRepository? contexts = null,
        BoldIdp.Application.Reviews.Creation.IExtractionSchemaService? schemas = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null,
        BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository? audit = null,
        BoldIdp.Application.Identity.ITenantUserRepository? users = null)
    {
        _users = users;
        _audit = audit;
        _versions = versions;
        _schemas = schemas;
        _contexts = contexts;
        _guard = guard;
        _documents = documents;
        _packages = packages;
    }

    /// <summary>When the review is assigned: when, by whom, and the comment left with the assignment (from the latest assign or reassign audit entry).</summary>
    private async Task<ReviewWorkspaceReviewDto> WithAssignmentAsync(ReviewWorkspaceReviewDto dto, Review review, Guid tenantId, CancellationToken ct)
    {
        if (review.AssignedTo is null)
        {
            return dto;
        }

        dto = dto with { AssignedAt = review.AssignedAt is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null };
        if (_audit is null)
        {
            return dto;
        }

        var entry = (await _audit.GetAuditHistoryAsync(tenantId, review.Id, ct))
            .LastOrDefault(a => a.EventType is nameof(ReviewAssigned) or nameof(ReviewReassigned));
        if (entry is null)
        {
            return dto;
        }

        return dto with
        {
            AssignedByName = entry.UserId is { } by ? await LockedByNameAsync(tenantId, by, ct) : null,
            AssignmentNotes = entry.Metadata.TryGetValue("notes", out var notes) && !string.IsNullOrWhiteSpace(notes) ? notes : null
        };
    }

    private async Task<string?> LockedByNameAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        if (_users is null) return null;
        var user = await _users.GetAsync(tenantId, userId, ct);
        return user is { IsDeleted: false } ? user.Name : null;
    }

    public async Task<ReviewWorkspaceResponse> Handle(GetReviewWorkspaceQuery request, CancellationToken cancellationToken)
    {
        var review = await _guard.GetReviewAsync(request.TenantId, request.ReviewId, cancellationToken);
        var document = await _documents.GetAsync(review.DocumentId, cancellationToken);
        var now = DateTime.UtcNow;
        var context = _contexts is null ? null : await _contexts.GetByIdAsync(review.DocumentId, cancellationToken);
        var classification = context?.ClassificationConfidence;
        var schemaChoice = review.IsTerminal ? null : await BoldIdp.Application.Reviews.Decisions.SchemaChoice.DescribeAsync(context, _packages, cancellationToken);

        var effective = review.GetEffectiveFields();
        var parsed = effective.Select(f => ParseLocation(f.LocationMetadata)).ToList();
        var unit = ViewerCoordinates.UnitFor(document?.ContentType, parsed);
        // The current package (a schema edit shows in reviews already created); the copy pinned at creation is only a fallback if it was purged.
        var package = await ReviewPackages.ResolveAsync(_versions, _packages, review, cancellationToken);
        // Rows are numbered over every extracted field, then only the schema's fields are sent (FR-7D.3).
        var placements = package is null ? null : ReviewFieldStructure.Place(effective.Select(f => f.FieldName).ToList(), package.Schema);
        var scope = ReviewScope.Resolve(package, effective, review.OriginalFields);
        bool InScope(DocumentExtractionField f) => scope is null || scope.Visible.Contains(f.Id);
        var aiValues = review.OriginalFields.Where(Review.IsAiValue).ToDictionary(f => f.Id, f => f.FieldValue);
        var fields = effective
            .Select((f, i) => (Field: f, Index: i))
            .Where(x => InScope(x.Field))
            .Select(x => ToField(x.Field, unit == ViewerCoordinates.Normalized && parsed[x.Index] is { } l ? ViewerCoordinates.Normalize(l) : parsed[x.Index], placements?[x.Index]))
            .Select(f => f with { FilledByAi = aiValues.TryGetValue(f.FieldId, out var filled) && filled == f.FieldValue })
            .ToList();
        var summary = ReviewSummaryDto.From(ReviewSummaryCalculator.Calculate(effective.Where(InScope).ToList()));

        var lockDto = review.Lock is { } l && !l.IsExpired(now)
            ? new ReviewWorkspaceLockDto(l.LockedBy, await LockedByNameAsync(request.TenantId, l.LockedBy, cancellationToken), l.AcquiredAt, l.ExpiresAt, request.CallerId is { } c && c == l.LockedBy)
            : null;

        var pageCount = effective.Count == 0 ? 1 : Math.Max(1, effective.Max(f => f.PageNumber ?? 0));
        var viewer = new ReviewWorkspaceViewerDto(
            ReviewWorkspaceViewer.DocumentUrl(review.DocumentId),
            string.IsNullOrWhiteSpace(document?.ContentType) ? null : document.ContentType,
            pageCount,
            unit,
            BoldIdp.Application.Abstractions.Viewer.ViewerPdfContent.RequiresConversion(document?.ContentType) ? "application/pdf" : null,
            ReviewWorkspaceViewer.DocumentUrl(review.DocumentId),
            BoldIdp.Application.Abstractions.Viewer.ViewerPdfContent.RequiresConversion(document?.ContentType));

        var dto = new ReviewWorkspaceReviewDto(
            review.Id, review.DocumentId, review.ExtractionId, review.DocumentName, review.DocumentType, review.SchemaName, review.SchemaVersion,
            review.ReviewStatus, review.ReviewReason, review.Reasons.ToList(), review.AssignedTo,
            review.AssignedTo is { } assignee ? await LockedByNameAsync(request.TenantId, assignee, cancellationToken) : null,
            review.CreatedAt, review.UpdatedAt, lockDto, review.Notes, ReviewRowVersion.Encode(review.RowVersion),
            review is { ApprovedBy: { } ab, ApprovedAt: { } aa } ? new ReviewWorkspaceDecisionDto(ab, DateTime.SpecifyKind(aa, DateTimeKind.Utc), review.ApprovalComments) : null,
            review is { RejectedBy: { } rb, RejectedAt: { } ra } ? new ReviewWorkspaceRejectionDto(rb, DateTime.SpecifyKind(ra, DateTimeKind.Utc), review.RejectionReason, review.RejectionComments) : null,
            classification is { } cc ? ConfidenceScale.ToPercent(cc) : null);
        dto = await WithAssignmentAsync(dto, review, request.TenantId, cancellationToken);

        return new ReviewWorkspaceResponse(dto, summary, viewer, fields, BuildValidation(package, package is null ? effective : WithoutCandidates(effective, review.OriginalFields, package.Schema), await ReviewRuleCheck.OverriddenAsync(_audit, review, cancellationToken)), await BuildApprovalAsync(review, scope, schemaChoice?.MustPick == true, cancellationToken),
            package is null ? null : ReviewFieldStructure.Nodes(package.Schema), package?.PackageVersion.Value, schemaChoice);
    }

    // Same inputs as the approve call: the schema's required fields plus the persisted draft. Terminal reviews have nothing left to approve.
    private async Task<ReviewApprovalDto?> BuildApprovalAsync(Review review, BoldIdp.Domain.Reviews.ReviewFieldScope? scope, bool mustPickSchema, CancellationToken cancellationToken)
    {
        if (review.IsTerminal)
        {
            return null;
        }

        var schema = _schemas is null ? null : await _schemas.GetSchemaAsync(review.DocumentType, cancellationToken);
        var required = BoldIdp.Application.Reviews.Creation.RequiredFieldResolver.RequiredFields(schema).Select(f => f.Name).ToList();
        var approval = ReviewApprovalDto.From(review.GetApprovalBlockers(required, scope));
        return mustPickSchema ? approval with { CanApprove = false } : approval;
    }

    // Re-evaluates the stored rules against the current (possibly edited) values, so fixing a field clears its issue.
    // REQ-1: rules never see the candidates that lost to a single-value field's best value.
    internal static IReadOnlyList<DocumentExtractionField> WithoutCandidates(IReadOnlyList<DocumentExtractionField> effective, IReadOnlyList<DocumentExtractionField> originals,
        BoldIdp.Domain.SchemaPackages.SchemaDefinition schema)
    {
        var candidates = BestValue.LosingIds(originals, schema);
        return effective.Where(f => !candidates.Contains(f.Id)).ToList();
    }

    internal static ReviewWorkspaceValidationDto? BuildValidation(BoldIdp.Domain.SchemaPackages.SchemaPackage? package, IReadOnlyList<DocumentExtractionField> effective, bool overridden = false)
    {
        if (package is null)
        {
            return null;
        }

        var inputs = effective.Select(f => new BoldIdp.Application.SchemaPackages.ValidationFieldInput(f.FieldName, f.FieldValue, f.Confidence)).ToArray();
        // FR-7D.6: rules run against the schema, per row for columns, so each issue names its exact cell.
        var issues = BoldIdp.Application.SchemaPackages.ValidationRuleEngine.Evaluate(package.ValidationRules, inputs, package.Schema)
            .Select(v => new ReviewWorkspaceValidationIssueDto(v.FieldName, v.RuleId, v.Code, v.Severity.ToString().ToLowerInvariant(), v.Message, v.SchemaPath, v.RowIndex, v.RelatedFields))
            .ToList();
        // Text in a number or date field, unless a number or date rule of the same cell already says so.
        issues.AddRange(ReviewTypeCheck.Problems(package.Schema, inputs.Select(i => (i.FieldName, i.Value)).ToList())
            .Where(p => !issues.Any(i => i.Code == p.Kind && i.RowIndex == p.RowIndex && string.Equals(i.SchemaPath, p.SchemaPath, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new ReviewWorkspaceValidationIssueDto(p.FieldName, $"type:{p.Kind}", p.Kind, "error", p.Message, p.SchemaPath, p.RowIndex, null))
            .ToList());
        // A rule that could not run (a field it reads is missing) is reported apart, never counted as a failure and never blocking.
        var notEvaluated = BoldIdp.Application.SchemaPackages.ValidationRuleEngine.NotEvaluated(inputs, package.Schema)
            .Select(v => new ReviewWorkspaceValidationIssueDto(v.FieldName, v.RuleId, v.Code, v.Severity.ToString().ToLowerInvariant(), v.Message, v.SchemaPath, v.RowIndex, v.RelatedFields, "notEvaluated"))
            .ToList();
        var settings = package.ReviewSettings;
        var hasError = issues.Any(i => i.Severity == "error");
        return new ReviewWorkspaceValidationDto(
            settings.RequireManualReview, settings.HighlightFailedFields, settings.BlockExportOnValidationFailure,
            // An override approval accepted the failures, so it does not block export (same rule as the export step).
            settings.BlockExportOnValidationFailure && hasError && !overridden, issues.Count, issues.Concat(notEvaluated).ToList());
    }

    private static ReviewWorkspaceFieldDto ToField(DocumentExtractionField f, LocationMetadata? location, ReviewFieldPlacement? placement) => new(
        f.Id, f.FieldName, string.IsNullOrEmpty(f.FieldValue) ? null : f.FieldValue, ConfidenceScale.ToPercent(f.Confidence), f.Source, f.PageNumber,
        f.ValidationStatus, location, ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) == FieldValidationStatus.Modified, ReviewState(f),
        placement?.SchemaPath, placement?.RowIndex, placement?.Required ?? false, f.SourceLabel);

    /// <summary>
    /// Field-level review lifecycle derived from stored state: AutoAccepted (accepted by threshold, untouched), NeedsReview,
    /// Validated (reviewer confirmed the value), Corrected (reviewer changed it) and Missing (no value). Who/when/before/after is in the FieldModified audit events.
    /// </summary>
    public static string ReviewState(DocumentExtractionField f) => ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) switch
    {
        FieldValidationStatus.Modified => "Corrected",
        FieldValidationStatus.Validated => string.Equals(f.Source, "Reviewer", StringComparison.Ordinal) ? "Validated" : "AutoAccepted",
        FieldValidationStatus.Missing => "Missing",
        _ => "NeedsReview"
    };

    private static LocationMetadata? ParseLocation(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LocationMetadata>(json, LocationJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
