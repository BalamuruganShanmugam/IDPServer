using System.Security.Claims;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using Xunit;

namespace BoldIdp.UnitTests.Identity;

/// <summary>Multi-role FR-005 / FR-006 (MR-019, MR-020, MR-021).</summary>
public sealed class PermissionScopesTests
{
    private static RoleAssignment Scoped(UserRole role, params string[] ids) => new(role, false, ids);

    private static RoleAssignment AllOf(UserRole role) => new(role, true, Array.Empty<string>());

    private static string Describe(PermissionScope? scope) =>
        scope is null ? "none" : scope.AllSchemas ? "all" : string.Join(",", scope.SchemaIds);

    public static TheoryData<RoleAssignment[], string, string, string> Fr006Rows => new()
    {
        { new[] { Scoped(UserRole.ManualReviewOperator, "inv") }, "inv", "none", "none" },
        { new[] { Scoped(UserRole.ManualReviewOperator, "inv"), Scoped(UserRole.ProcessingSupervisor, "po") }, "inv,po", "po", "po" },
        { new[] { AllOf(UserRole.ManualReviewOperator), Scoped(UserRole.ProcessingSupervisor, "po") }, "all", "po", "po" },
        { new[] { Scoped(UserRole.ManualReviewOperator, "inv"), AllOf(UserRole.TenantAdmin) }, "all", "all", "all" },
        { new[] { Scoped(UserRole.ProcessingSupervisor, "po"), AllOf(UserRole.SchemaDesigner) }, "po", "po", "all" },
    };

    [Theory]
    [MemberData(nameof(Fr006Rows))]
    public void Scope_Is_The_Union_Of_Granting_Roles(RoleAssignment[] roles, string work, string assign, string analytics)
    {
        var scopes = PermissionScopes.For(roles);
        Assert.Equal(work, Describe(scopes.GetValueOrDefault("Review.Work")));
        Assert.Equal(assign, Describe(scopes.GetValueOrDefault("Review.Assign")));
        Assert.Equal(analytics, Describe(scopes.GetValueOrDefault("Analytics.Read")));
    }

    [Fact]
    public void Overlapping_Roles_List_Each_Permission_Once_Sorted()
    {
        var permissions = RolePermissionMap.PermissionsFor(new[] { UserRole.ManualReviewOperator, UserRole.ProcessingSupervisor, UserRole.SchemaDesigner });
        Assert.Equal(new[]
        {
            "Analytics.Read", "Documents.Classify", "Integrations.Manage", "Integrations.Read", "Review.Assign", "Review.Audit.Read",
            "Review.Read", "Review.Work", "Schema.Manage", "Schema.Read"
        }, permissions.ToArray());
    }

    [Fact]
    public void All_31_Role_Combinations_Give_The_Same_Result_In_Any_Order()
    {
        var roles = UserRoles.DisplayOrder.ToArray();
        var random = new Random(31);
        for (var mask = 1; mask < 32; mask++)
        {
            var set = roles.Where((_, i) => (mask & (1 << i)) != 0).Select(r => Scoped(r, "a", "b")).ToArray();
            var shuffled = set.OrderBy(_ => random.Next()).ToArray();

            Assert.Equal(RolePermissionMap.PermissionsFor(set.Select(r => r.Role)), RolePermissionMap.PermissionsFor(shuffled.Select(r => r.Role)));
            var a = PermissionScopes.For(set);
            var b = PermissionScopes.For(shuffled);
            Assert.Equal(a.Keys, b.Keys);
            Assert.All(a.Keys, k => Assert.Equal(Describe(a[k]), Describe(b[k])));
        }
    }

    [Fact]
    public void Claims_Round_Trip_Through_The_Principal()
    {
        var scopes = PermissionScopes.For(new[] { Scoped(UserRole.ManualReviewOperator, "inv"), Scoped(UserRole.ProcessingSupervisor) });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(PermissionScopes.ToClaims(scopes), "test"));

        Assert.Equal("inv", Describe(PermissionScopes.FromPrincipal(principal, "Review.Work")));
        Assert.Equal("", Describe(PermissionScopes.FromPrincipal(principal, "Review.Assign")));
        Assert.Equal("", Describe(PermissionScopes.FromPrincipal(principal, "Schema.Read")));
        Assert.Equal("inv", Describe(PermissionScopes.FromPrincipal(principal, PermissionScopes.Any)));
    }

    [Fact]
    public void Principal_Without_Scope_Claims_Is_Not_Limited() =>
        Assert.True(PermissionScopes.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity("test")), "Review.Work").AllSchemas);

    [Fact]
    public void Schema_Access_Without_Schema_Is_Covered_Only_By_All()
    {
        Assert.True(SchemaAccess.All.Covers(null));
        Assert.False(SchemaAccess.Only(new[] { "Invoice" }).Covers(null));
        Assert.True(SchemaAccess.Only(new[] { "Invoice" }).Covers("invoice"));
        Assert.False(SchemaAccess.Only(new[] { "Invoice" }).Covers("PO"));
    }
}
