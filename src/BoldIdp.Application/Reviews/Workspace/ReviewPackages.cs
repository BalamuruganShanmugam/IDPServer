using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// The schema package a review works with is the current one, so a schema edit shows in reviews already created. Versioning is
/// phase 2. The copy pinned at creation is used only when the current package cannot be found (for example it was purged).
/// </summary>
public static class ReviewPackages
{
    public static async Task<SchemaPackage?> ResolveAsync(IPackageVersionStore? versions, ISchemaPackageRepository? packages, Review review, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        var current = await ReviewScope.FindPackageAsync(packages, review.SchemaName, cancellationToken);
        if (current is not null) return current;
        if (versions is not null && await versions.GetPinAsync(review.Id, cancellationToken) is { } pin)
            return await versions.GetAsync(pin.PackageId, pin.Version, cancellationToken);
        return null;
    }

    public static async Task PinAsync(IPackageVersionStore versions, Review review, SchemaPackage package, CancellationToken cancellationToken)
    {
        await versions.SaveAsync(package, cancellationToken);
        await versions.PinAsync(review.Id, review.TenantId, new PackagePin(package.PackageId.Value, package.PackageVersion.Value), cancellationToken);
    }
}
