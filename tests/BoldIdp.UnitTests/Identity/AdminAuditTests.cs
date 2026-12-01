using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class AdminAuditTests
{
    private readonly FixedClock _clock = new(Now);
    private readonly InMemoryAdminAuditEventRepository _events = new();
    private readonly AdminAuditLog _log;
    private readonly AdminAuditQueryService _query;
    private readonly AdminActor _actor = new(Guid.NewGuid(), "Asha Verma");

    public AdminAuditTests()
    {
        _log = new AdminAuditLog(_events, new DefaultTenantProvider(), _clock, NullLogger<AdminAuditLog>.Instance);
        _query = new AdminAuditQueryService(_events, new DefaultTenantProvider());
    }

    [Theory]
    [InlineData("User Created", "User")]
    [InlineData("User Invited", "User")]
    [InlineData("Invitation Resent", "User")]
    [InlineData("User Updated", "User")]
    [InlineData("User Enabled", "User")]
    [InlineData("User Disabled", "User")]
    [InlineData("User Deleted", "User")]
    [InlineData("Role Assigned", "User")]
    [InlineData("Role Removed", "User")]
    [InlineData("Schema Assigned", "Permission")]
    [InlineData("Schema Removed", "Permission")]
    [InlineData("Allow All Current and Future Skills Enabled", "Permission")]
    [InlineData("Allow All Current and Future Skills Disabled", "Permission")]
    [InlineData("Login Success", "Security")]
    [InlineData("Login Failure", "Security")]
    [InlineData("Password Reset Requested", "Security")]
    [InlineData("Password Reset By Admin", "Security")]
    [InlineData("Password Reset Completed", "Security")]
    [InlineData("Schema Created", "Schema")]
    [InlineData("Schema Updated", "Schema")]
    [InlineData("Schema Deleted", "Schema")]
    [InlineData("Schema Cloned", "Schema")]
    [InlineData("Schema Published", "Schema")]
    public void CategoryOf_Maps_Every_Action(string action, string category) =>
        Assert.Equal(category, AdminAuditActions.CategoryOf(action));

    [Fact]
    public async Task Write_Stores_Snapshot_And_Category()
    {
        var user = Invited();
        await _log.WriteAsync(AdminAuditActions.RoleAssigned, _actor, AuditTarget.ForUser(user), "Schema Designer");

        var stored = Assert.Single((await _events.ListAsync(Tenant, null, 1, 10)).Items);
        Assert.Equal("User", stored.Category);
        Assert.Equal("Asha Verma", stored.ActorName);
        Assert.Equal("User", stored.TargetType);
        Assert.Equal(user.Name, stored.TargetName);
        Assert.Equal("Schema Designer", stored.Details);
        Assert.Equal(Now, stored.OccurredOn);
    }

    [Fact]
    public async Task Write_Uses_Unknown_User_For_Blank_Actor_Name()
    {
        await _log.WriteAsync(AdminAuditActions.LoginFailure, new AdminActor(null, ""), AuditTarget.None, "Unknown email");
        Assert.Equal("Unknown user", Assert.Single((await _events.ListAsync(Tenant, null, 1, 10)).Items).ActorName);
    }

    [Fact]
    public async Task Write_Stores_Null_For_Blank_Details()
    {
        await _log.WriteAsync(AdminAuditActions.UserCreated, _actor, AuditTarget.None, "  ");
        Assert.Null(Assert.Single((await _events.ListAsync(Tenant, null, 1, 10)).Items).Details);
    }

    [Fact]
    public async Task List_Is_Newest_First_With_Stable_Order_For_Same_Time()
    {
        await _log.WriteAsync(AdminAuditActions.UserCreated, _actor, AuditTarget.None, "A");
        _clock.Now = Now.AddMinutes(1);
        await _log.WriteAsync(AdminAuditActions.UserCreated, _actor, AuditTarget.None, "B");
        await _log.WriteAsync(AdminAuditActions.UserCreated, _actor, AuditTarget.None, "C");

        var page = await _query.ListAsync(null, 1, 50);
        Assert.Equal(new[] { "C", "B", "A" }, page.Items.Select(i => i.Details).ToArray());
    }

    [Fact]
    public async Task List_Filters_By_Category_And_Ignores_Unknown_Category()
    {
        await _log.WriteAsync(AdminAuditActions.UserCreated, _actor, AuditTarget.None);
        await _log.WriteAsync(AdminAuditActions.LoginFailure, _actor, AuditTarget.None);
        await _log.WriteAsync(AdminAuditActions.SchemaCreated, _actor, AuditTarget.None);

        var security = await _query.ListAsync("Security", 1, 50);
        Assert.All(security.Items, i => Assert.Equal("Security", i.Category));
        Assert.Single(security.Items);
        Assert.Equal(3, (await _query.ListAsync("nonsense", 1, 50)).Total);
    }

    [Fact]
    public async Task List_Clamps_Page_And_Page_Size()
    {
        Assert.Equal(1, (await _query.ListAsync(null, 0, 50)).Page);
        Assert.Equal(100, (await _query.ListAsync(null, 1, 1000)).PageSize);
        Assert.Equal(1, (await _query.ListAsync(null, 1, 0)).PageSize);
    }

    [Fact]
    public async Task List_Pages_Results()
    {
        for (var i = 0; i < 120; i++)
        {
            await _log.WriteAsync(AdminAuditActions.UserUpdated, _actor, AuditTarget.None, i.ToString());
        }

        var page = await _query.ListAsync(null, 3, 50);
        Assert.Equal(20, page.Items.Count);
        Assert.Equal(120, page.Total);
    }
}
