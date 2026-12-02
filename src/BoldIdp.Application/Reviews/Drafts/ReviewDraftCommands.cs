using System.Text.Json;
using System.Text.Json.Serialization;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BoldIdp.Application.Reviews.Drafts;

public static class ReviewFieldChangeMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Converts request DTOs to domain changes; the canonical bounding region is stored as JSON (S-004R §1.2).</summary>
    public static IReadOnlyList<FieldChange> ToChanges(IReadOnlyList<ModifiedFieldDto>? fields) =>
        (fields ?? Array.Empty<ModifiedFieldDto>())
            .Select(f => new FieldChange(f.FieldId, f.FieldValue, LocationMetadataRules.OrNull(f.LocationMetadata) is { } region ? JsonSerializer.Serialize(region, Json) : null, f.Action))
            .ToList();
}

/// <summary>Shared by draft/approve/reject: serialized per review, rowVersion check, mutate, save, drain (D-S004R-07-01/-02).</summary>
public static class ReviewMutationRunner
{
    /// <summary>
    /// Returns the audit entry of an earlier successful run with the same correlation id by the same user, so a repeat is a no-op (S-004R §2.3).
    /// </summary>
    public static async Task<ReviewAudit?> FindPreviousAsync(IReviewAuditRepository audit, Review review, Guid userId, string eventType, Guid? correlationId, CancellationToken ct)
    {
        if (correlationId is not { } id || id == Guid.Empty)
        {
            return null;
        }

        var history = await audit.GetAuditHistoryAsync(review.TenantId, review.Id, ct);
        return history.LastOrDefault(a => a.EventType == eventType && a.UserId == userId
            && a.Metadata.TryGetValue(ReviewAuditMapper.CorrelationKey, out var c) && c == id.ToString());
    }
}

/// <summary>
/// <see cref="Approval"/> is the server's verdict after this save, from the same rule and inputs the approve call enforces (IDP-RV-003),
/// so a client learns what is still blocking approval without a second call. Absent when the schema service is not available.
/// </summary>
public sealed record SaveReviewDraftResponse(
    Guid ReviewId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    ReviewSummaryDto Summary,
    DateTime SavedAt,
    string RowVersion,
    ReviewApprovalDto? Approval = null);

public sealed record SaveReviewDraftCommand(
    Guid TenantId,
    Guid UserId,
    Guid ReviewId,
    bool CanManage,
    IReadOnlyList<ModifiedFieldDto>? ModifiedFields,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null) : IRequest<SaveReviewDraftResponse>;

public sealed class SaveReviewDraftCommandValidator : AbstractValidator<SaveReviewDraftCommand>
{
    public SaveReviewDraftCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x).Custom((x, ctx) => Validation.ReviewValidation.Forward(new Validation.SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(x.ModifiedFields, x.Notes, x.RowVersion, x.CorrelationId)), ctx));
    }
}

public sealed class SaveReviewDraftCommandHandler : IRequestHandler<SaveReviewDraftCommand, SaveReviewDraftResponse>
{
    private readonly ReviewLockService _locks;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _audit;
    private readonly ReviewEventDrain _drain;
    private readonly IExtractionSchemaService? _schemas;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly ILogger<SaveReviewDraftCommandHandler> _logger;
    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;

    public SaveReviewDraftCommandHandler(ReviewLockService locks, IReviewRepository reviews, IReviewAuditRepository audit, ReviewEventDrain drain, ILogger<SaveReviewDraftCommandHandler>? logger = null, IExtractionSchemaService? schemas = null,
        BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null)
    {
        _versions = versions;
        _packages = packages;
        _schemas = schemas;
        _logger = logger ?? NullLogger<SaveReviewDraftCommandHandler>.Instance;
        _locks = locks;
        _reviews = reviews;
        _audit = audit;
        _drain = drain;
    }

    public Task<SaveReviewDraftResponse> Handle(SaveReviewDraftCommand request, CancellationToken cancellationToken) =>
        _locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            // Recovery: events left by an earlier attempt whose audit write failed are drained first, so a retry replays instead of 409 (D-S004R-08-03).
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            var previous = await ReviewMutationRunner.FindPreviousAsync(_audit, review, request.UserId, nameof(ReviewDraftSaved), request.CorrelationId, cancellationToken);
            if (previous is not null)
            {
                return await ResponseAsync(review, previous.OccurredAt, cancellationToken);
            }

            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            // FR-7D.4: the stored counts the queue shows cover only the fields the reviewer sees.
            var package = await BoldIdp.Application.Reviews.Workspace.ReviewPackages.ResolveAsync(_versions, _packages, review, cancellationToken);
            var scope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(package, review.GetEffectiveFields(), review.OriginalFields);
            review.SaveDraft(request.UserId, ReviewFieldChangeMapper.ToChanges(request.ModifiedFields), request.Notes, _locks.Options.Duration, now, request.CanManage, scope);
            await _reviews.UpdateAsync(review, cancellationToken);
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            _logger.LogInformation(
                "Review draft saved ReviewId={ReviewId} DocumentId={DocumentId} UserId={UserId} ModifiedFieldCount={ModifiedFieldCount} IssueCount={IssueCount}",
                review.Id, review.DocumentId, request.UserId, request.ModifiedFields?.Count ?? 0, review.IssueCount);
            return await ResponseAsync(review, now, cancellationToken);
        }, cancellationToken);

    private async Task<SaveReviewDraftResponse> ResponseAsync(Review review, DateTime savedAt, CancellationToken cancellationToken) =>
        new(review.Id, review.ReviewStatus, ReviewSummaryDto.From(review.GetSummary()), DateTime.SpecifyKind(savedAt, DateTimeKind.Utc), ReviewRowVersion.Encode(review.RowVersion),
            await ApprovalVerdictAsync(review, cancellationToken));

    // Same inputs as the approve call: the schema's required fields plus the persisted draft. A terminal review has nothing left to approve.
    private async Task<ReviewApprovalDto?> ApprovalVerdictAsync(Review review, CancellationToken cancellationToken)
    {
        if (_schemas is null || review.IsTerminal)
        {
            return null;
        }

        var schema = await _schemas.GetSchemaAsync(review.DocumentType, cancellationToken);
        var required = RequiredFieldResolver.RequiredFields(schema).Select(f => f.Name).ToList();
        // Same scope as the workspace and the approve call (FR-7D.3): only fields the reviewer sees block approval.
        var package = await BoldIdp.Application.Reviews.Workspace.ReviewPackages.ResolveAsync(_versions, _packages, review, cancellationToken);
        var scope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(package, review.GetEffectiveFields(), review.OriginalFields);
        return ReviewApprovalDto.From(review.GetApprovalBlockers(required, scope));
    }
}
