using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>
/// Which permission claims each role grants. The union over all of a user's roles is used, sorted by permission (ordinal).
/// TenantAdmin: everything. SchemaDesigner: schemas and integrations. ManualReviewOperator / ProcessingSupervisor: review.
/// Analytics.Read (Monitor and Analytics): TenantAdmin, SchemaDesigner, ProcessingSupervisor.
/// Documents.Upload: TenantAdmin, DocumentProcessor. Documents.Classify: TenantAdmin, DocumentProcessor, ProcessingSupervisor.
/// </summary>
public static class RolePermissionMap
{
    public static IReadOnlyList<(string ClaimType, string Permission)> ClaimsFor(IEnumerable<UserRole> roles)
    {
        var set = new HashSet<(string, string)>();
        foreach (var role in roles)
        {
            switch (role)
            {
                case UserRole.TenantAdmin:
                    foreach (var p in ReviewPermissions.All)
                    {
                        set.Add((ReviewPermissions.ClaimType, p));
                    }

                    foreach (var p in SchemaPermissions.All)
                    {
                        set.Add((SchemaPermissions.ClaimType, p));
                    }

                    foreach (var p in EmailIntakePermissions.All)
                    {
                        set.Add((EmailIntakePermissions.ClaimType, p));
                    }

                    foreach (var p in AdminPermissions.All)
                    {
                        set.Add((AdminPermissions.ClaimType, p));
                    }

                    set.Add((AnalyticsPermissions.ClaimType, AnalyticsPermissions.Read));
                    foreach (var p in DocumentPermissions.All)
                    {
                        set.Add((DocumentPermissions.ClaimType, p));
                    }

                    break;
                case UserRole.SchemaDesigner:
                    foreach (var p in SchemaPermissions.All)
                    {
                        set.Add((SchemaPermissions.ClaimType, p));
                    }

                    foreach (var p in EmailIntakePermissions.All)
                    {
                        set.Add((EmailIntakePermissions.ClaimType, p));
                    }

                    set.Add((AnalyticsPermissions.ClaimType, AnalyticsPermissions.Read));
                    break;
                case UserRole.ManualReviewOperator:
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Read));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Work));
                    break;
                case UserRole.ProcessingSupervisor:
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Read));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Work));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Assign));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.AuditRead));
                    set.Add((ReviewPermissions.ClaimType, ReviewPermissions.Override));
                    set.Add((AnalyticsPermissions.ClaimType, AnalyticsPermissions.Read));
                    set.Add((DocumentPermissions.ClaimType, DocumentPermissions.Classify));
                    break;
                case UserRole.DocumentProcessor:
                    set.Add((DocumentPermissions.ClaimType, DocumentPermissions.Upload));
                    set.Add((DocumentPermissions.ClaimType, DocumentPermissions.Classify));
                    break;
            }
        }

        return set.OrderBy(c => c.Item2, StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyList<string> PermissionsFor(IEnumerable<UserRole> roles) =>
        ClaimsFor(roles).Select(c => c.Permission).Distinct(StringComparer.Ordinal).ToArray();
}
