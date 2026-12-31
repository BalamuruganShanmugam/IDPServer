using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Reviews;
using MediatR;

namespace BoldIdp.Application.Reviews.Assignment;

/// <summary>One person a review can be assigned to, with the number of open (Needs Review or In Review) reviews assigned to them now.</summary>
public sealed record AssignableReviewerDto(Guid UserId, string Name, string Email, IReadOnlyList<string> Roles, int OpenReviews);

/// <summary>Who a review can be assigned to. The Assign dialog and the check of an assignment use the same rule.</summary>
public sealed class ReviewerRoleLookup(ITenantUserRepository users) : Authorization.IReviewerRoleLookup
{
    /// <summary>The roles that grant Review.Work (see <see cref="RolePermissionMap"/>).</summary>
    private static readonly HashSet<UserRole> ReviewRoles = new() { UserRole.TenantAdmin, UserRole.ManualReviewOperator, UserRole.ProcessingSupervisor };

    public static bool CanReview(TenantUser user) =>
        !user.IsDeleted && user.Status is UserStatus.Accepted or UserStatus.Active && user.Roles.Any(r => ReviewRoles.Contains(r.Role));

    public async Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        await users.GetAsync(tenantId, userId, cancellationToken) is { } user && user.TenantId == tenantId && CanReview(user);
}

/// <summary>Active users of the tenant who can work reviews, for the Assign / Reassign dialog.</summary>
public sealed record GetAssignableReviewersQuery(Guid TenantId) : IRequest<IReadOnlyList<AssignableReviewerDto>>;

public sealed class GetAssignableReviewersQueryHandler : IRequestHandler<GetAssignableReviewersQuery, IReadOnlyList<AssignableReviewerDto>>
{
    private readonly ITenantUserRepository _users;
    private readonly IReviewRepository _reviews;

    public GetAssignableReviewersQueryHandler(ITenantUserRepository users, IReviewRepository reviews)
    {
        _users = users;
        _reviews = reviews;
    }

    public async Task<IReadOnlyList<AssignableReviewerDto>> Handle(GetAssignableReviewersQuery request, CancellationToken cancellationToken)
    {
        var people = (await _users.ListAsync(request.TenantId, cancellationToken))
            .Where(u => u.TenantId == request.TenantId && ReviewerRoleLookup.CanReview(u))
            .ToList();
        if (people.Count == 0)
        {
            return Array.Empty<AssignableReviewerDto>();
        }

        var open = new Dictionary<Guid, int>();
        foreach (var status in new[] { ReviewStatus.NeedsReview, ReviewStatus.InReview })
        {
            foreach (var review in await _reviews.ListAsync(request.TenantId, status, cancellationToken))
            {
                if (review.AssignedTo is { } assignee)
                {
                    open[assignee] = open.GetValueOrDefault(assignee) + 1;
                }
            }
        }

        return people
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
            .Select(u => new AssignableReviewerDto(
                u.Id,
                u.Name,
                u.Email,
                UserRoles.DisplayOrder.Where(role => u.Roles.Any(r => r.Role == role)).Select(UserRoles.Label).ToList(),
                open.GetValueOrDefault(u.Id)))
            .ToList();
    }
}
