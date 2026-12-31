using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.SchemaPackages;
using MediatR;

namespace BoldIdp.Application.Reviews.Workspace;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ValidateReviewRequest(IReadOnlyList<ModifiedFieldDto>? ModifiedFields);

/// <summary>Rules evaluated on the values a reviewer is typing, before saving. Read-only.</summary>
public sealed record ValidateReviewQuery(Guid TenantId, Guid ReviewId, IReadOnlyList<ModifiedFieldDto>? ModifiedFields) : IRequest<ReviewWorkspaceValidationDto?>, IReviewScopedRequest
{
    public string ScopePermission => ReviewPermissions.Work;
}

public sealed class ValidateReviewQueryHandler : IRequestHandler<ValidateReviewQuery, ReviewWorkspaceValidationDto?>
{
    private readonly ReviewTenantGuard _guard;
    private readonly ISchemaPackageRepository? _packages;
    private readonly IPackageVersionStore? _versions;

    public ValidateReviewQueryHandler(ReviewTenantGuard guard, ISchemaPackageRepository? packages = null, IPackageVersionStore? versions = null)
    {
        _guard = guard;
        _packages = packages;
        _versions = versions;
    }

    public async Task<ReviewWorkspaceValidationDto?> Handle(ValidateReviewQuery request, CancellationToken cancellationToken)
    {
        var review = await _guard.GetReviewAsync(request.TenantId, request.ReviewId, cancellationToken);
        var package = await ReviewPackages.ResolveAsync(_versions, _packages, review, cancellationToken);
        if (package is null) return null;
        var effective = review.PreviewEffectiveFields(ReviewFieldChangeMapper.ToChanges(request.ModifiedFields));
        var losing = BestValue.LosingIds(review.OriginalFields, package.Schema);
        return GetReviewWorkspaceQueryHandler.BuildValidation(package, effective.Where(f => !losing.Contains(f.Id)).ToList());
    }
}
