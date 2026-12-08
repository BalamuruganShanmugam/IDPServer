using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Validation;
using FluentValidation;
using BoldIdp.Domain.Reviews;
using MediatR;

namespace BoldIdp.Application.Reviews.Audit;

public sealed record ReviewAuditActorDto(Guid? Id, string? Name = null, string? Role = null);

public sealed record ReviewAuditChangeDto(string? Before, string? After);

public sealed record ReviewAuditContextDto(string? CorrelationId, string? IpAddress);

public sealed record ReviewAuditValueDto(string? FieldValue, string? ValidationStatus, string? LocationMetadata);

public sealed record ReviewAuditFieldChangeDto(Guid FieldId, string? FieldName, ReviewAuditValueDto Before, ReviewAuditValueDto After);

public sealed record ReviewAuditEntryDto(
    Guid AuditId,
    Guid ReviewId,
    Guid TenantId,
    string EventType,
    DateTime OccurredAt,
    ReviewAuditActorDto Actor,
    IReadOnlyList<ReviewAuditFieldChangeDto> FieldChanges,
    IReadOnlyDictionary<string, ReviewAuditChangeDto> Changes,
    ReviewAuditContextDto Context,
    IReadOnlyDictionary<string, string> Metadata,
    string? Signature = null,
    string? SignatureKeyId = null);

public sealed record ReviewAuditResponse(IReadOnlyList<ReviewAuditEntryDto> Items, int TotalCount, int Page, int PageSize, bool HasMore);

public sealed record GetReviewAuditQuery(Guid TenantId, Guid ReviewId, int Page = 1, int PageSize = 10, string? EventType = null, string? FieldId = null)
    : IRequest<ReviewAuditResponse>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.AuditRead;
}

public sealed class GetReviewAuditQueryValidator : AbstractValidator<GetReviewAuditQuery>
{
    public GetReviewAuditQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).OverridePropertyName("page").WithMessage("page must be at least 1.").WithErrorCode("OutOfRange");
        RuleFor(x => x.PageSize).InclusiveBetween(1, ReviewLimits.MaxPageSize).OverridePropertyName("pageSize")
            .WithMessage($"pageSize must be between 1 and {ReviewLimits.MaxPageSize}.").WithErrorCode("OutOfRange");
        RuleFor(x => x.FieldId).Must(v => Guid.TryParse(v, out _)).When(x => !string.IsNullOrWhiteSpace(x.FieldId))
            .OverridePropertyName("fieldId").WithMessage("fieldId must be a guid.").WithErrorCode("InvalidValue");
    }
}

public sealed class GetReviewAuditQueryHandler : IRequestHandler<GetReviewAuditQuery, ReviewAuditResponse>
{
    private readonly ReviewTenantGuard _guard;
    private readonly IReviewAuditRepository _audit;

    public GetReviewAuditQueryHandler(ReviewTenantGuard guard, IReviewAuditRepository audit)
    {
        _guard = guard;
        _audit = audit;
    }

    public async Task<ReviewAuditResponse> Handle(GetReviewAuditQuery request, CancellationToken cancellationToken)
    {
        await _guard.GetReviewAsync(request.TenantId, request.ReviewId, cancellationToken);
        var query = new ReviewAuditQuery(
            ReviewId: request.ReviewId,
            EventType: string.IsNullOrWhiteSpace(request.EventType) ? null : request.EventType,
            FieldId: Guid.TryParse(request.FieldId, out var fieldId) ? fieldId : null);
        var total = await _audit.CountAuditEntriesAsync(request.TenantId, query, cancellationToken);
        var page = await _audit.GetAuditEntriesAsync(request.TenantId,
            query with { Skip = (request.Page - 1) * request.PageSize, Take = request.PageSize }, cancellationToken);
        return new ReviewAuditResponse(page.Select(ToDto).ToArray(), total, request.Page, request.PageSize, (long)request.Page * request.PageSize < total);
    }

    internal static ReviewAuditEntryDto ToDto(BoldIdp.Domain.Reviews.ReviewAudit e)
    {
        string? Get(string k) => e.Metadata.TryGetValue(k, out var v) ? v : null;
        static string? NullIfEmpty(string? v) => string.IsNullOrEmpty(v) ? null : v;

        var fieldChanges = new List<ReviewAuditFieldChangeDto>();
        if (e.FieldId is { } fieldId)
        {
            fieldChanges.Add(new ReviewAuditFieldChangeDto(fieldId, Get("fieldName"),
                new ReviewAuditValueDto(Get("beforeValue"), Get("beforeStatus"), Get("beforeLocationMetadata")),
                new ReviewAuditValueDto(Get("afterValue"), Get("afterStatus"), Get("afterLocationMetadata"))));
        }

        // S-004R §8.3: before/after for status, assignment, lock and notes (derived from the signed entry payload).
        var changes = new Dictionary<string, ReviewAuditChangeDto>();
        switch (e.EventType)
        {
            case nameof(ReviewCreated):
                changes["reviewStatus"] = new(null, nameof(ReviewStatus.NeedsReview));
                break;
            case nameof(ReviewStarted):
            case nameof(ReviewApproved):
            case nameof(ReviewRejected):
            case nameof(ReviewSuperseded):
                changes["reviewStatus"] = new(Get("statusBefore"), Get("statusAfter"));
                break;
            case nameof(ReviewAssigned):
                changes["assignedTo"] = new(null, Get("assignedTo"));
                break;
            case nameof(ReviewReassigned):
                changes["assignedTo"] = new(NullIfEmpty(Get("previousReviewer")), Get("newReviewer"));
                break;
            case nameof(ReviewLocked):
                changes["lockOwner"] = new(null, e.UserId?.ToString());
                break;
            case nameof(ReviewUnlocked):
                changes["lockOwner"] = new(Get("previousOwner"), null);
                break;
            case nameof(ReviewApprovalOverridden):
                changes["overrideReason"] = new(null, Get("reason"));
                break;
            case nameof(ReviewDraftSaved):
                changes["notes"] = new(NullIfEmpty(Get("notesBefore")), NullIfEmpty(Get("notesAfter")));
                break;
        }

        return new ReviewAuditEntryDto(e.Id, e.ReviewId, e.TenantId, e.EventType, e.OccurredAt,
            new ReviewAuditActorDto(e.UserId, Get(ReviewAuditMapper.ActorNameKey), Get(ReviewAuditMapper.ActorRoleKey)),
            fieldChanges, changes, new ReviewAuditContextDto(Get(ReviewAuditMapper.CorrelationKey), Get(ReviewAuditMapper.IpAddressKey)),
            e.Metadata, e.Signature, e.SignatureKeyId);
    }
}
