using System.Text.Json.Serialization;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BoldIdp.Application.Reviews.Decisions;

public sealed record ApproveReviewResponse(
    Guid ReviewId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    Guid ApprovedBy,
    DateTime ApprovedAt,
    ReviewSummaryDto Summary,
    string? DocumentStatus = null,
    Guid? DocumentId = null);

public sealed record RejectReviewResponse(
    Guid ReviewId,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    Guid RejectedBy,
    DateTime RejectedAt,
    string Reason,
    string? DocumentStatus = null,
    Guid? DocumentId = null);

public sealed record ApproveReviewCommand(
    Guid TenantId,
    Guid UserId,
    Guid ReviewId,
    bool CanManage,
    IReadOnlyList<ModifiedFieldDto>? ModifiedFields,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null,
    string? OverrideReason = null,
    bool CanOverride = false,
    Guid? SessionId = null,
    long? LockGeneration = null) : IRequest<ApproveReviewResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed record RejectReviewCommand(
    Guid TenantId,
    Guid UserId,
    Guid ReviewId,
    bool CanManage,
    string? Reason,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null,
    Guid? SessionId = null,
    long? LockGeneration = null) : IRequest<RejectReviewResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Work;
}

public sealed class ApproveReviewCommandValidator : AbstractValidator<ApproveReviewCommand>
{
    public ApproveReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x).Custom((x, ctx) => Validation.ReviewValidation.Forward(new Validation.ApproveReviewRequestValidator().Validate(new ApproveReviewRequest(x.ModifiedFields, x.Notes, x.RowVersion, x.CorrelationId, x.OverrideReason)), ctx));
    }
}

public sealed class RejectReviewCommandValidator : AbstractValidator<RejectReviewCommand>
{
    public RejectReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x).Custom((x, ctx) => Validation.ReviewValidation.Forward(new Validation.RejectReviewRequestValidator().Validate(new RejectReviewRequest(x.Reason, x.Notes, x.RowVersion, x.CorrelationId)), ctx));
    }
}

public sealed class ApproveReviewCommandHandler : IRequestHandler<ApproveReviewCommand, ApproveReviewResponse>
{
    private readonly ReviewLockService _locks;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _audit;
    private readonly ReviewEventDrain _drain;
    private readonly IExtractionSchemaService _schemas;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly ILogger<ApproveReviewCommandHandler> _logger;
    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;

    public ApproveReviewCommandHandler(ReviewLockService locks, IReviewRepository reviews, IReviewAuditRepository audit, ReviewEventDrain drain, IExtractionSchemaService schemas, BoldIdp.Domain.IDocumentRepository? documents = null, ILogger<ApproveReviewCommandHandler>? logger = null,
        BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null)
    {
        _versions = versions;
        _packages = packages;
        _logger = logger ?? NullLogger<ApproveReviewCommandHandler>.Instance;
        _documents = documents;
        _locks = locks;
        _reviews = reviews;
        _audit = audit;
        _drain = drain;
        _schemas = schemas;
    }

    public Task<ApproveReviewResponse> Handle(ApproveReviewCommand request, CancellationToken cancellationToken) =>
        _locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            // Recovery: events left by an earlier attempt whose audit write failed are drained first, so a retry replays instead of 409 (D-S004R-08-03).
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            var previous = await ReviewMutationRunner.FindPreviousAsync(_audit, review, request.UserId, nameof(ReviewApproved), request.CorrelationId, cancellationToken);
            if (previous is not null)
            {
                return await ResponseAsync(review, previous.OccurredAt, cancellationToken);
            }

            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            review.EnsureCanWrite(request.UserId, now, requireInReview: true, "approve", request.CanManage);

            // ST-SCHSEL 9: close schemas of the same kind wait for a person's pick. Fresh read: the pick is stored on the document.
            if (_documents is not null && SchemaChoice.MustPick(await _documents.GetByIdAsync(review.DocumentId, cancellationToken)))
            {
                throw new ReviewDomainException(ReviewFailureKind.Validation, SchemaChoice.PickFirst);
            }

            // S-004R §1.10: final schema verification at approval re-resolves required fields from the schema service.
            var schema = await _schemas.GetSchemaAsync(review.DocumentType, cancellationToken);
            var required = RequiredFieldResolver.RequiredFields(schema).Select(f => f.Name).ToList();
            var changes = ReviewFieldChangeMapper.ToChanges(request.ModifiedFields);

            // FR-7D.3: fields outside the review scope (not in the schema, or optional and never extracted) do not block approval.
            var package = await BoldIdp.Application.Reviews.Workspace.ReviewPackages.ResolveAsync(_versions, _packages, review, cancellationToken);
            var scope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(package, review.GetEffectiveFields(), review.OriginalFields);

            var overrideReason = string.IsNullOrWhiteSpace(request.OverrideReason) ? null : request.OverrideReason.Trim();
            Func<IReadOnlyList<BoldIdp.Domain.DocumentExtractionField>, IReadOnlyList<ApprovalRuleIssue>>? ruleCheck = package is null ? null : approved =>
            {
                // Not a rule: an override never lets text into a number or date field.
                var losing = BoldIdp.Application.Reviews.Workspace.BestValue.LosingIds(review.OriginalFields, package.Schema);
                var mistyped = BoldIdp.Application.Reviews.Workspace.ReviewTypeCheck.Problems(package.Schema, approved.Where(f => !losing.Contains(f.Id)).Select(f => (f.FieldName, (string?)f.FieldValue)).ToList());
                if (mistyped.Count > 0) throw BoldIdp.Application.Reviews.Workspace.ReviewTypeCheck.Refusal(mistyped);

                var issues = BoldIdp.Application.Reviews.Workspace.ReviewRuleCheck.Issues(package, approved, review.OriginalFields);
                if (overrideReason is not null && !request.CanOverride && issues.Any(i => i.Severity == "error"))
                {
                    throw new ReviewDomainException(ReviewFailureKind.Forbidden, "Overriding failed validation rules requires the Review.Override permission.");
                }

                return issues;
            };

            review.Approve(request.UserId, changes, request.Notes, required, now, request.CanManage, scope, ruleCheck,
                overrideReason is not null && request.CanOverride ? new ApprovalOverride(overrideReason) : null, _locks.ClaimFor(request.SessionId, request.LockGeneration));
            await _reviews.UpdateAsync(review, cancellationToken);
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            _logger.LogInformation(
                "Review approved ReviewId={ReviewId} DocumentId={DocumentId} UserId={UserId} ModifiedFieldCount={ModifiedFieldCount}",
                review.Id, review.DocumentId, request.UserId, request.ModifiedFields?.Count ?? 0);
            return await ResponseAsync(review, now, cancellationToken);
        }, cancellationToken);

    private async Task<ApproveReviewResponse> ResponseAsync(Review review, DateTime approvedAt, CancellationToken ct) =>
        new(review.Id, review.ReviewStatus, review.CompletedBy ?? Guid.Empty, DateTime.SpecifyKind(review.CompletedAt ?? approvedAt, DateTimeKind.Utc),
            ReviewSummaryDto.From(ReviewSummaryCalculator.Calculate(review.GetEffectiveFields())),
            await DocumentStatusReader.ReadAsync(_documents, review, ct), review.DocumentId);
}

public sealed class RejectReviewCommandHandler : IRequestHandler<RejectReviewCommand, RejectReviewResponse>
{
    private readonly ReviewLockService _locks;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _audit;
    private readonly ReviewEventDrain _drain;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    private readonly ILogger<RejectReviewCommandHandler> _logger;

    public RejectReviewCommandHandler(ReviewLockService locks, IReviewRepository reviews, IReviewAuditRepository audit, ReviewEventDrain drain, BoldIdp.Domain.IDocumentRepository? documents = null, ILogger<RejectReviewCommandHandler>? logger = null)
    {
        _logger = logger ?? NullLogger<RejectReviewCommandHandler>.Instance;
        _documents = documents;
        _locks = locks;
        _reviews = reviews;
        _audit = audit;
        _drain = drain;
    }

    public Task<RejectReviewResponse> Handle(RejectReviewCommand request, CancellationToken cancellationToken) =>
        _locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            // Recovery: events left by an earlier attempt whose audit write failed are drained first, so a retry replays instead of 409 (D-S004R-08-03).
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            var previous = await ReviewMutationRunner.FindPreviousAsync(_audit, review, request.UserId, nameof(ReviewRejected), request.CorrelationId, cancellationToken);
            if (previous is not null)
            {
                return await ResponseAsync(review, cancellationToken);
            }

            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            review.Reject(request.UserId, request.Reason!, request.Notes, now, request.CanManage, _locks.ClaimFor(request.SessionId, request.LockGeneration));
            await _reviews.UpdateAsync(review, cancellationToken);
            await _drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            _logger.LogInformation(
                "Review rejected ReviewId={ReviewId} DocumentId={DocumentId} UserId={UserId} Reason={Reason}",
                review.Id, review.DocumentId, request.UserId, request.Reason);
            return await ResponseAsync(review, cancellationToken);
        }, cancellationToken);

    private async Task<RejectReviewResponse> ResponseAsync(Review review, CancellationToken ct) =>
        new(review.Id, review.ReviewStatus, review.CompletedBy ?? Guid.Empty, DateTime.SpecifyKind(review.CompletedAt ?? DateTime.UtcNow, DateTimeKind.Utc),
            review.RejectionReason ?? string.Empty,
            await DocumentStatusReader.ReadAsync(_documents, review, ct), review.DocumentId);
}

/// <summary>Reads the canonical document status (updated by the event drain) so a decision response reports it.</summary>
internal static class DocumentStatusReader
{
    public static async Task<string?> ReadAsync(BoldIdp.Domain.IDocumentRepository? documents, Review review, CancellationToken ct)
    {
        if (documents is null)
        {
            return null;
        }

        var document = await documents.GetByIdAsync(review.DocumentId, ct);
        return document?.Status.ToString();
    }
}
