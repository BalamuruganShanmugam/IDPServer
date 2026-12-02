using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// REQ-2 (FR-7D.9): the schema package a review works with is the version it was pinned to at creation, so later package edits
/// affect only new documents. A review with no pin yet (created before pinning existed) is pinned to the current package the first
/// time it is used; a pinned snapshot that is no longer stored falls back to the current package. Without a version store, the
/// current package is used, as before.
/// </summary>
public static class ReviewPackages
{
    public static async Task<SchemaPackage?> ResolveAsync(IPackageVersionStore? versions, ISchemaPackageRepository? packages, Review review, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (versions is not null && await versions.GetPinAsync(review.Id, cancellationToken) is { } pin)
            return await versions.GetAsync(pin.PackageId, pin.Version, cancellationToken)
                ?? await ReviewScope.FindPackageAsync(packages, review.SchemaName, cancellationToken);

        var current = await ReviewScope.FindPackageAsync(packages, review.SchemaName, cancellationToken);
        if (versions is not null && current is not null) await PinAsync(versions, review, current, cancellationToken);
        return current;
    }

    public static async Task PinAsync(IPackageVersionStore versions, Review review, SchemaPackage package, CancellationToken cancellationToken)
    {
        await versions.SaveAsync(package, cancellationToken);
        await versions.PinAsync(review.Id, review.TenantId, new PackagePin(package.PackageId.Value, package.PackageVersion.Value), cancellationToken);
    }
}
