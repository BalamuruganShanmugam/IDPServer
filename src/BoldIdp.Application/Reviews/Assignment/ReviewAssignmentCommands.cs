using System.Text.Json.Serialization;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Assignment;

public sealed record AssignReviewResponse(
    Guid ReviewId,
    Guid AssignedTo,
    string? AssignedToName,
    DateTime AssignedAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus);

public sealed record ReassignReviewResponse(
    Guid ReviewId,
    Guid? PreviousReviewer,
    Guid NewReviewer,
    DateTime ReassignedAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus);

public sealed record AssignReviewCommand(Guid TenantId, Guid UserId, Guid ReviewId, Guid ReviewerId, string? Notes, string? RowVersion, Guid? CorrelationId = null) : IRequest<AssignReviewResponse>, BoldIdp.Application.Reviews.Authorization.IReviewAssigneeRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Assign;

    public Guid AssigneeId => ReviewerId;
}

public sealed record ReassignReviewCommand(Guid TenantId, Guid UserId, Guid ReviewId, bool CanManage, Guid ToReviewerId, string? Reason, string? Notes, string? RowVersion, Guid? CorrelationId = null) : IRequest<ReassignReviewResponse>, BoldIdp.Application.Reviews.Authorization.IReviewAssigneeRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.Assign;

    public Guid AssigneeId => ToReviewerId;
}

public sealed class AssignReviewCommandValidator : AbstractValidator<AssignReviewCommand>
{
    public AssignReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x).Custom((x, ctx) => Validation.ReviewValidation.Forward(new Validation.AssignReviewRequestValidator().Validate(new AssignReviewRequest(x.ReviewerId, x.Notes, x.RowVersion, x.CorrelationId)), ctx));
    }
}

public sealed class ReassignReviewCommandValidator : AbstractValidator<ReassignReviewCommand>
{
    public ReassignReviewCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x).Custom((x, ctx) => Validation.ReviewValidation.Forward(new Validation.ReassignReviewRequestValidator().Validate(new ReassignReviewRequest(x.ToReviewerId, x.Reason, x.Notes, x.RowVersion, x.CorrelationId)), ctx));
    }
}

public sealed class AssignReviewCommandHandler : IRequestHandler<AssignReviewCommand, AssignReviewResponse>
{
    private readonly ReviewLockService _locks;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _audit;
    private readonly ReviewEventDrain _drain;
    private readonly ReviewTenantGuard _guard;

    public AssignReviewCommandHandler(ReviewLockService locks, IReviewRepository reviews, IReviewAuditRepository audit, ReviewEventDrain drain, ReviewTenantGuard guard)
    {
        _locks = locks;
        _reviews = reviews;
        _audit = audit;
        _drain = drain;
        _guard = guard;
    }

    public Task<AssignReviewResponse> Handle(AssignReviewCommand request, CancellationToken cancellationToken) =>
        _locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            var correlation = ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current);
            await _drain.DrainAsync(review, correlation, cancellationToken);
            var previous = await ReviewMutationRunner.FindPreviousAsync(_audit, review, request.UserId, nameof(ReviewAssigned), request.CorrelationId, cancellationToken);
            if (previous is not null)
            {
                return Response(review, previous.OccurredAt);
            }

            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            await _guard.EnsureAssignableReviewerAsync(request.TenantId, request.ReviewerId, "reviewerId", cancellationToken);
            review.Assign(request.ReviewerId, request.UserId, now, request.Notes);
            await _reviews.UpdateAsync(review, cancellationToken);
            await _drain.DrainAsync(review, correlation, cancellationToken);
            return Response(review, now);
        }, cancellationToken);

    private static AssignReviewResponse Response(Review review, DateTime at) =>
        new(review.Id, review.AssignedTo ?? Guid.Empty, null, DateTime.SpecifyKind(review.AssignedAt ?? at, DateTimeKind.Utc), review.ReviewStatus);
}

public sealed class ReassignReviewCommandHandler : IRequestHandler<ReassignReviewCommand, ReassignReviewResponse>
{
    private readonly ReviewLockService _locks;
    private readonly IReviewRepository _reviews;
    private readonly IReviewAuditRepository _audit;
    private readonly ReviewEventDrain _drain;
    private readonly ReviewTenantGuard _guard;

    public ReassignReviewCommandHandler(ReviewLockService locks, IReviewRepository reviews, IReviewAuditRepository audit, ReviewEventDrain drain, ReviewTenantGuard guard)
    {
        _locks = locks;
        _reviews = reviews;
        _audit = audit;
        _drain = drain;
        _guard = guard;
    }

    public Task<ReassignReviewResponse> Handle(ReassignReviewCommand request, CancellationToken cancellationToken) =>
        _locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            var correlation = ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current);
            await _drain.DrainAsync(review, correlation, cancellationToken);
            var previous = await ReviewMutationRunner.FindPreviousAsync(_audit, review, request.UserId, nameof(ReviewReassigned), request.CorrelationId, cancellationToken);
            if (previous is not null)
            {
                return new ReassignReviewResponse(review.Id, Guid.TryParse(previous.Metadata.GetValueOrDefault("previousReviewer"), out var p) ? p : null,
                    review.AssignedTo ?? Guid.Empty, DateTime.SpecifyKind(previous.OccurredAt, DateTimeKind.Utc), review.ReviewStatus);
            }

            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            await _guard.EnsureAssignableReviewerAsync(request.TenantId, request.ToReviewerId, "toReviewerId", cancellationToken);
            var before = review.AssignedTo;
            review.Reassign(request.ToReviewerId, request.Reason!, request.UserId, request.CanManage, now, request.Notes);
            await _reviews.UpdateAsync(review, cancellationToken);
            await _drain.DrainAsync(review, correlation, cancellationToken);
            return new ReassignReviewResponse(review.Id, before, request.ToReviewerId, DateTime.SpecifyKind(now, DateTimeKind.Utc), review.ReviewStatus);
        }, cancellationToken);
}
