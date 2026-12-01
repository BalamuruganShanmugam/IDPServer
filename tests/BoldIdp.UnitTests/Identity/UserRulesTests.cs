using BoldIdp.Domain.Identity;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class UserRulesTests
{
    [Theory]
    [InlineData("", "a@b.co")]
    [InlineData("  ", "a@b.co")]
    [InlineData("Ann", "")]
    [InlineData("Ann", null)]
    public void Empty_Name_Or_Email_Returns_Only_The_General_Error(string? name, string? email)
    {
        var error = Assert.Single(UserRules.ValidateProfile(name, email));
        Assert.Equal("general", error.Field);
        Assert.Equal("Enter name and email on General tab", error.Message);
    }

    [Fact]
    public void Name_Longer_Than_100_Is_Rejected()
    {
        var error = Assert.Single(UserRules.ValidateProfile(new string('a', 101), "a@b.co"));
        Assert.Equal("name", error.Field);
        Assert.Equal("Name must be 100 characters or fewer", error.Message);
        Assert.Empty(UserRules.ValidateProfile(new string('a', 100), "a@b.co"));
    }

    [Theory]
    [InlineData("no-at")]
    [InlineData("a@b")]
    [InlineData("a b@c.co")]
    public void Invalid_Email_Is_Rejected(string email)
    {
        var error = Assert.Single(UserRules.ValidateProfile("Ann", email));
        Assert.Equal("email", error.Field);
        Assert.Equal("Enter a valid email address", error.Message);
    }

    [Fact]
    public void Too_Long_Email_Is_Rejected()
    {
        var error = Assert.Single(UserRules.ValidateProfile("Ann", new string('a', 245) + "@contoso.co"));
        Assert.Equal("email", error.Field);
    }

    [Fact]
    public void NormalizeEmail_Trims_And_Lowercases() =>
        Assert.Equal("asha@contoso.example", UserRules.NormalizeEmail("  Asha@Contoso.Example "));

    [Fact]
    public void No_Roles_Returns_Pick_At_Least_One_Role()
    {
        var error = Assert.Single(UserRules.ValidateRoles(Array.Empty<RoleAssignment>()));
        Assert.Equal("roles", error.Field);
        Assert.Equal("Pick at least one role", error.Message);
    }

    [Fact]
    public void Scoped_Role_Without_Schemas_Requires_Allow_All()
    {
        var roles = RoleAssignment.NormalizeAll(new[] { Role(UserRole.ProcessingSupervisor, false) });
        var error = Assert.Single(UserRules.ValidateRoles(roles));
        Assert.Equal("Select at least one schema or turn on Allow All Current and Future Skills for Processing Supervisor", error.Message);
    }

    [Fact]
    public void Scoped_Role_With_Schemas_Is_Valid() =>
        Assert.Empty(UserRules.ValidateRoles(RoleAssignment.NormalizeAll(new[] { Role(UserRole.ManualReviewOperator, false, "pkg_invoice") })));

    [Theory]
    [InlineData(UserRole.TenantAdmin)]
    [InlineData(UserRole.SchemaDesigner)]
    public void NormalizeAll_Forces_All_Schemas_For_TenantAdmin_And_SchemaDesigner(UserRole role)
    {
        var normalized = Assert.Single(RoleAssignment.NormalizeAll(new[] { Role(role, false, "x") }));
        Assert.True(normalized.AllSchemas);
        Assert.Empty(normalized.SchemaIds);
    }

    [Fact]
    public void NormalizeAll_Keeps_First_Duplicate_And_Sorts_By_Display_Order()
    {
        var normalized = RoleAssignment.NormalizeAll(new[]
        {
            Role(UserRole.ProcessingSupervisor),
            Role(UserRole.TenantAdmin),
            Role(UserRole.ProcessingSupervisor, false, "a"),
        });

        Assert.Equal(new[] { UserRole.TenantAdmin, UserRole.ProcessingSupervisor }, normalized.Select(r => r.Role).ToArray());
        Assert.True(normalized[1].AllSchemas);
    }

    [Fact]
    public void NormalizeAll_Deduplicates_And_Trims_Schema_Ids()
    {
        var normalized = Assert.Single(RoleAssignment.NormalizeAll(new[] { Role(UserRole.DocumentProcessor, false, " a ", "a", "", "b") }));
        Assert.Equal(new[] { "a", "b" }, normalized.SchemaIds.ToArray());
    }

    [Theory]
    [InlineData("abc12345", true)]
    [InlineData("abcdefgh", false)]
    [InlineData("12345678", false)]
    [InlineData("ab1", false)]
    [InlineData(null, false)]
    public void Password_Policy(string? password, bool expected) =>
        Assert.Equal(expected, UserRules.IsValidPassword(password));

    [Theory]
    [InlineData("TenantAdmin", true)]
    [InlineData("tenantadmin", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_Is_Exact_And_Case_Sensitive(string? value, bool expected) =>
        Assert.Equal(expected, UserRoles.TryParse(value, out _));

    [Fact]
    public void Labels_Match_Master_Spec()
    {
        Assert.Equal("Tenant Administrator", UserRoles.Label(UserRole.TenantAdmin));
        Assert.Equal("Schema Designer", UserRoles.Label(UserRole.SchemaDesigner));
        Assert.Equal("Document Processor", UserRoles.Label(UserRole.DocumentProcessor));
        Assert.Equal("Manual Review Operator", UserRoles.Label(UserRole.ManualReviewOperator));
        Assert.Equal("Processing Supervisor", UserRoles.Label(UserRole.ProcessingSupervisor));
    }

    [Fact]
    public void Last_Admin_Rule_Blocks_Removing_The_Only_Active_Admin()
    {
        var admin = Active();
        Assert.True(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin }, admin, false));
    }

    [Fact]
    public void Last_Admin_Rule_Allows_When_Another_Active_Admin_Exists()
    {
        var admin = Active();
        var other = Active("Ben", "ben@contoso.example");
        Assert.False(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin, other }, admin, false));
    }

    [Fact]
    public void Last_Admin_Rule_Ignores_Disabled_Or_Invited_Other_Admins()
    {
        var admin = Active();
        var disabled = Active("Ben", "ben@contoso.example");
        disabled.Disable(Now);
        Assert.True(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin, disabled }, admin, false));

        var invited = Invited("Cara", "cara@contoso.example", Role(UserRole.TenantAdmin));
        Assert.True(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin, invited }, admin, false));
    }

    [Fact]
    public void Last_Admin_Rule_Ignores_Non_Admin_Targets()
    {
        var admin = Active();
        var processor = Active("Dev", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        Assert.False(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin, processor }, processor, false));
    }

    [Fact]
    public void Last_Admin_Rule_Allows_Changes_That_Keep_The_Target_Admin()
    {
        var admin = Active();
        Assert.False(UserRules.WouldRemoveLastActiveTenantAdmin(new[] { admin }, admin, true));
    }
}
