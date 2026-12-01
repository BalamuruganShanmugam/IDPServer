using System.Security.Claims;
using BoldIdp.Application.Reviews.Errors;

namespace BoldIdp.Application.Reviews.Authorization;

/// <summary>Caller facts every review endpoint needs. <see cref="UserId"/> is null when the subject is not a guid (S-004R §10.1).</summary>
public sealed record ReviewRequestContext(Guid TenantId, Guid? UserId, IReadOnlySet<string> Permissions)
{
    /// <summary>The caller id for operations that act as a user; 401 when the principal has no guid identifier.</summary>
    public Guid RequireUserId() => UserId ?? throw new ReviewUnauthorizedException("The token does not carry a valid user identifier (guid).");
}

/// <summary>Single place where review controllers read tenant, user and permissions from the principal.</summary>
public interface IReviewPrincipalResolver
{
    ReviewRequestContext Resolve(ClaimsPrincipal principal);
}

public sealed class ReviewPrincipalResolver : IReviewPrincipalResolver
{
    private readonly ITenantProvider _tenantProvider;

    public ReviewPrincipalResolver(ITenantProvider tenantProvider) => _tenantProvider = tenantProvider;

    public ReviewRequestContext Resolve(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true)
        {
            throw new ReviewUnauthorizedException();
        }

        // TEMPORARY: tenant claims are ignored. Remove when SDK-015 Multi-Tenant Framework is implemented.
        var tenantId = _tenantProvider.GetTenantId();

        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        Guid? userId = Guid.TryParse(subject, out var id) && id != Guid.Empty ? id : null;
        var permissions = principal.FindAll(ReviewPermissions.ClaimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        return new ReviewRequestContext(tenantId, userId, permissions);
    }
}
