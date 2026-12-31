using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using MediatR;

namespace BoldIdp.Application.Reviews.Authorization;

/// <summary>A request about one review that needs the review's schema in the caller's scope for <see cref="ScopePermission"/>.</summary>
public interface IReviewScopedRequest
{
    Guid TenantId { get; }

    Guid ReviewId { get; }

    string ScopePermission { get; }
}

/// <summary>A request that gives a review to another user; that user must be able to work reviews of its schema (FR-011.3).</summary>
public interface IReviewAssigneeRequest : IReviewScopedRequest
{
    Guid AssigneeId { get; }
}

/// <summary>
/// FR-011.2/3: a review outside the caller's scope is reported as not found (404, D-06), so its existence is not revealed.
/// Runs before the handler, so no handler repeats the check.
/// </summary>
public sealed class ReviewScopeBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IReviewRepository _reviews;
    private readonly ICallerSchemaScope _scope;
    private readonly ITenantUserRepository _users;
    private readonly ISchemaScopeResolver _resolver;

    public ReviewScopeBehavior(IReviewRepository reviews, ICallerSchemaScope scope, ITenantUserRepository users, ISchemaScopeResolver resolver)
    {
        _reviews = reviews;
        _scope = scope;
        _users = users;
        _resolver = resolver;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IReviewScopedRequest scoped)
        {
            return await next();
        }

        var access = await _scope.ForAsync(scoped.ScopePermission, cancellationToken);
        var needsAssigneeCheck = request is IReviewAssigneeRequest;
        if (access.IsAll && !needsAssigneeCheck)
        {
            return await next();
        }

        // A missing review is left to the handler, which reports it the usual way.
        var review = await _reviews.GetAsync(scoped.TenantId, scoped.ReviewId, cancellationToken);
        if (review is null)
        {
            return await next();
        }

        if (!access.Covers(review.SchemaName))
        {
            throw new ReviewNotFoundException(scoped.ReviewId);
        }

        if (request is IReviewAssigneeRequest assign)
        {
            var assignee = await _users.GetAsync(scoped.TenantId, assign.AssigneeId, cancellationToken);
            if (assignee is not null)
            {
                var scopes = PermissionScopes.For(assignee.Roles);
                var work = scopes.TryGetValue(ReviewPermissions.Work, out var s) ? s : new PermissionScope(false, Array.Empty<string>());
                if (!(await _resolver.ResolveAsync(work, cancellationToken)).Covers(review.SchemaName))
                {
                    var schema = review.SchemaName ?? review.DocumentType;
                    throw new ReviewRequestValidationException(
                        new[] { new ValidationErrorDto("reviewerId", $"This user cannot work reviews for {schema}.", "AssigneeOutOfScope") },
                        $"This user cannot work reviews for {schema}.");
                }
            }
        }

        return await next();
    }
}

/// <summary>
/// A request about one document that needs the document's schema in the caller's scope for <see cref="ScopePermission"/>. Every request with a
/// DocumentId must implement it (SecurityRulesTests).
/// </summary>
public interface IDocumentScopedRequest
{
    Guid DocumentId { get; }

    /// <summary>A permission, or <see cref="PermissionScopes.Any"/> (the default) for document reads that need only sign-in (R-4.3). A request that changes the document names the permission of its route.</summary>
    string ScopePermission => PermissionScopes.Any;
}

/// <summary>FR-011.2/5 for document-keyed requests: out of scope is 404 (D-06). Unclassified documents are not limited.</summary>
public sealed class DocumentScopeBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly ICallerSchemaScope _scope;

    public DocumentScopeBehavior(BoldIdp.Domain.IDocumentRepository documents, ICallerSchemaScope scope)
    {
        _documents = documents;
        _scope = scope;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IDocumentScopedRequest scoped)
        {
            return await next();
        }

        var access = await _scope.ForAsync(scoped.ScopePermission, cancellationToken);
        if (!access.IsAll)
        {
            var document = await _documents.GetByIdAsync(scoped.DocumentId, cancellationToken);
            if (document is not null && !string.IsNullOrWhiteSpace(document.SchemaName) && !access.Covers(document.SchemaName))
            {
                throw new OutOfScopeException();
            }
        }

        return await next();
    }
}
