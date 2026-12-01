using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class UserAdministrationServiceTests
{
    private sealed class FakeSchemas : ISchemaOptionsSource
    {
        public Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SchemaOption>>(new[]
            {
                new SchemaOption("pkg_contract", "Contract"),
                new SchemaOption("pkg_invoice", "Invoice"),
                new SchemaOption("pkg_po", "Purchase Order"),
            });
    }

    private sealed class Harness
    {
        public FixedClock Clock { get; } = new(Now);
        public InMemoryTenantUserRepository Users { get; } = new();
        public InMemoryAuthSessionStore Sessions { get; } = new();
        public InMemoryAdminAuditEventRepository Events { get; } = new();
        public InMemoryInvitationOutbox Outbox { get; } = new();
        public UserAdministrationService Service { get; }
        public AdminActor Admin { get; } = new(Guid.NewGuid(), "Asha Verma");

        public Harness()
        {
            var tenant = new DefaultTenantProvider();
            var audit = new AdminAuditLog(Events, tenant, Clock, NullLogger<AdminAuditLog>.Instance);
            Service = new UserAdministrationService(Users, Sessions, new SecureTokenService(),
                new LoggingInvitationEmailSender(Outbox, NullLogger<LoggingInvitationEmailSender>.Instance),
                new FakeSchemas(), audit, new UserMutationGate(), tenant,
                Options.Create(new IdentitySettings { InvitationBaseUrl = "https://idp.example" }), Clock,
                NullLogger<UserAdministrationService>.Instance);
        }

        public async Task<TenantUser> SeedActiveAsync(string name, string email, params RoleAssignment[] roles)
        {
            var user = TenantUser.CreateActive(Tenant, name, email, roles, "pw", Clock.Now);
            await Users.SaveAsync(user);
            return user;
        }

        public async Task<AuthSession> SeedSessionAsync(Guid userId)
        {
            var session = new AuthSession(Guid.NewGuid(), Tenant, userId, Guid.NewGuid().ToString("N"), Clock.Now, Clock.Now.AddHours(8), false);
            await Sessions.SaveAsync(session);
            return session;
        }

        public async Task<IReadOnlyList<string>> ActionsAsync() =>
            (await Events.ListAsync(Tenant, null, 1, 100)).Items.Reverse().Select(e => e.Details is null ? e.Action : $"{e.Action}: {e.Details}").ToArray();
    }

    private static RoleAssignmentDto R(string role, bool all = true, params string[] ids) => new(role, all, ids);

    private static CreateUserRequest NewUser(string email = "marco@contoso.example", params RoleAssignmentDto[] roles) => new()
    {
        Name = "Marco Ortiz",
        Email = email,
        Roles = roles.Length == 0 ? new[] { R("SchemaDesigner") } : roles
    };

    private static UpdateUserRequest Edit(UserDto user, string? name = null, string? email = null, IReadOnlyList<RoleAssignmentDto>? roles = null, string? status = null) => new()
    {
        Name = name ?? user.Name,
        Email = email ?? user.Email,
        Roles = roles ?? user.Roles,
        Status = status
    };

    private static async Task<IReadOnlyList<UserValidationError>> ValidationErrors(Func<Task> action) =>
        (await Assert.ThrowsAsync<UserValidationException>(action)).Errors;

    private static async Task<string> Conflict(Func<Task> action) =>
        (await Assert.ThrowsAsync<UserConflictException>(action)).Message;

    [Fact]
    public async Task Create_Saves_Invited_User_With_Expiry_And_Actions()
    {
        var h = new Harness();
        var user = await h.Service.CreateAsync(NewUser(), h.Admin);
        Assert.Equal("Invited", user.Status);
        Assert.Equal(Now.AddDays(14), user.InvitationExpiresOn);
        Assert.Equal(new[] { "Edit", "ResendInvite", "Delete" }, user.AllowedActions.ToArray());
    }

    [Fact]
    public async Task Create_Sends_Invitation_Email_With_Accept_Link()
    {
        var h = new Harness();
        await h.Service.CreateAsync(NewUser(), h.Admin);
        var email = h.Outbox.LatestFor("marco@contoso.example")!;
        Assert.Equal("You're invited to Bold IDP", email.Subject);
        Assert.StartsWith("https://idp.example/accept-invitation?token=", email.AcceptUrl);
        Assert.Contains("Asha Verma invited you to Bold IDP.", email.Body);
        Assert.Contains("This link expires on 07-Dec-2026 09:00 UTC.", email.Body);
    }

    [Fact]
    public async Task Invite_And_Resend_Report_The_Email_Delivery()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        Assert.Equal("NotConfigured", created.InvitationDelivery);
        Assert.Equal("NotConfigured", (await h.Service.ResendInvitationAsync(created.Id, h.Admin)).InvitationDelivery);
        Assert.Null((await h.Service.GetAsync(created.Id, h.Admin)).InvitationDelivery);
        Assert.Null((await h.Service.UpdateAsync(created.Id, Edit(created, name: "Marco O."), h.Admin)).InvitationDelivery);
        Assert.Equal("NotConfigured", (await h.Service.UpdateAsync(created.Id, Edit(created, email: "marco3@contoso.example"), h.Admin)).InvitationDelivery);
    }

    [Fact]
    public async Task Create_Stores_Only_The_Token_Hash()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        var token = QueryHelpers.ParseQuery(new Uri(h.Outbox.LatestFor("marco@contoso.example")!.AcceptUrl).Query)["token"].ToString();
        var stored = (await h.Users.GetAsync(Tenant, created.Id))!;
        Assert.Equal(new SecureTokenService().Hash(token), stored.InvitationTokenHash);
        Assert.NotEqual(token, stored.InvitationTokenHash);
    }

    [Fact]
    public async Task Create_Writes_Audit_Events_In_Order()
    {
        var h = new Harness();
        await h.Service.CreateAsync(NewUser(roles: new[] { R("ProcessingSupervisor", false, "pkg_invoice", "pkg_po"), R("SchemaDesigner") }), h.Admin);
        Assert.Equal(new[]
        {
            "User Created",
            "Role Assigned: Schema Designer",
            "Role Assigned: Processing Supervisor",
            "Schema Assigned: Processing Supervisor: Invoice",
            "Schema Assigned: Processing Supervisor: Purchase Order",
            "User Invited: marco@contoso.example",
        }, (await h.ActionsAsync()).ToArray());
    }

    [Fact]
    public async Task Create_With_Allow_All_Writes_Allow_All_Event()
    {
        var h = new Harness();
        await h.Service.CreateAsync(NewUser(roles: R("ManualReviewOperator")), h.Admin);
        Assert.Contains("Allow All Current and Future Skills Enabled: Manual Review Operator", await h.ActionsAsync());
    }

    [Fact]
    public async Task Create_Rejects_Empty_Name_With_General_Message()
    {
        var h = new Harness();
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser() with { Name = "" }, h.Admin));
        Assert.Contains(new UserValidationError("general", "Enter name and email on General tab"), errors);
        Assert.Empty(await h.Users.ListAsync(Tenant));
    }

    [Fact]
    public async Task Create_Rejects_Duplicate_Email_Case_Insensitively()
    {
        var h = new Harness();
        await h.Service.CreateAsync(NewUser(), h.Admin);
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser("MARCO@Contoso.example"), h.Admin));
        Assert.Contains(new UserValidationError("email", "Email already exists in this tenant"), errors);
    }

    [Fact]
    public async Task Create_Allows_Email_Of_A_Deleted_User()
    {
        var h = new Harness();
        var first = await h.Service.CreateAsync(NewUser(), h.Admin);
        await h.Service.DeleteAsync(first.Id, h.Admin);
        var second = await h.Service.CreateAsync(NewUser(), h.Admin);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task Create_Rejects_No_Roles()
    {
        var h = new Harness();
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser() with { Roles = Array.Empty<RoleAssignmentDto>() }, h.Admin));
        Assert.Contains(new UserValidationError("roles", "Pick at least one role"), errors);
    }

    [Fact]
    public async Task Create_Rejects_Unknown_Role_Without_Extra_Pick_Role_Error()
    {
        var h = new Harness();
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser(roles: R("Bogus")), h.Admin));
        Assert.Equal(new[] { new UserValidationError("roles", "Unknown role: Bogus") }, errors.ToArray());
    }

    [Fact]
    public async Task Create_Rejects_Unknown_Schema()
    {
        var h = new Harness();
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser(roles: R("ProcessingSupervisor", false, "pkg_missing")), h.Admin));
        Assert.Contains(new UserValidationError("roles", "One or more selected schemas no longer exist."), errors);
    }

    [Fact]
    public async Task Create_Rejects_Scoped_Role_Without_Schemas()
    {
        var h = new Harness();
        var errors = await ValidationErrors(() => h.Service.CreateAsync(NewUser(roles: R("DocumentProcessor", false)), h.Admin));
        Assert.Contains(errors, e => e.Message == "Select at least one schema or turn on Allow All Current and Future Skills for Document Processor");
    }

    [Fact]
    public async Task Update_Changes_Name_And_Writes_User_Updated()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        var dto = await h.Service.GetAsync(seeded.Id, h.Admin);
        var updated = await h.Service.UpdateAsync(seeded.Id, Edit(dto, name: "Dev Two"), h.Admin);
        Assert.Equal("Dev Two", updated.Name);
        Assert.Contains("User Updated: Changed: Name", await h.ActionsAsync());
    }

    [Fact]
    public async Task Update_Changes_Email_Of_Invited_User_And_Resends()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        var oldHash = (await h.Users.GetAsync(Tenant, created.Id))!.InvitationTokenHash;

        await h.Service.UpdateAsync(created.Id, Edit(created, email: "marco2@contoso.example"), h.Admin);

        Assert.NotNull(h.Outbox.LatestFor("marco2@contoso.example"));
        var actions = await h.ActionsAsync();
        Assert.Equal(new[] { "User Updated: Changed: Email", "Invitation Resent: marco2@contoso.example" }, actions.TakeLast(2).ToArray());
        Assert.Null(await h.Users.FindByInvitationTokenHashAsync(oldHash!));
    }

    [Fact]
    public async Task Update_Rejects_Email_Change_For_Active_User()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        var dto = await h.Service.GetAsync(seeded.Id, h.Admin);
        var errors = await ValidationErrors(() => h.Service.UpdateAsync(seeded.Id, Edit(dto, email: "other@contoso.example"), h.Admin));
        Assert.Contains(new UserValidationError("email", "Email can only be changed before the invitation is accepted."), errors);
    }

    [Fact]
    public async Task Update_Role_Diff_Writes_Removed_Added_And_Schema_Changes()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example",
            Role(UserRole.ProcessingSupervisor, false, "pkg_invoice"), Role(UserRole.DocumentProcessor));
        var dto = await h.Service.GetAsync(seeded.Id, h.Admin);
        var before = (await h.ActionsAsync()).Count;

        await h.Service.UpdateAsync(seeded.Id, Edit(dto, roles: new[] { R("ProcessingSupervisor", false, "pkg_po"), R("SchemaDesigner") }), h.Admin);

        Assert.Equal(new[]
        {
            "Role Removed: Document Processor",
            "Role Assigned: Schema Designer",
            "Schema Removed: Processing Supervisor: Invoice",
            "Schema Assigned: Processing Supervisor: Purchase Order",
        }, (await h.ActionsAsync()).Skip(before).ToArray());
    }

    [Fact]
    public async Task Update_Allow_All_Toggle_Writes_Enabled_And_Disabled()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.ProcessingSupervisor, false, "pkg_invoice"));
        var dto = await h.Service.GetAsync(seeded.Id, h.Admin);

        var count = (await h.ActionsAsync()).Count;
        dto = await h.Service.UpdateAsync(seeded.Id, Edit(dto, roles: new[] { R("ProcessingSupervisor") }), h.Admin);
        Assert.Equal(new[]
        {
            "Allow All Current and Future Skills Enabled: Processing Supervisor",
            "Schema Removed: Processing Supervisor: Invoice",
        }, (await h.ActionsAsync()).Skip(count).ToArray());

        count = (await h.ActionsAsync()).Count;
        await h.Service.UpdateAsync(seeded.Id, Edit(dto, roles: new[] { R("ProcessingSupervisor", false, "pkg_po") }), h.Admin);
        Assert.Equal(new[]
        {
            "Allow All Current and Future Skills Disabled: Processing Supervisor",
            "Schema Assigned: Processing Supervisor: Purchase Order",
        }, (await h.ActionsAsync()).Skip(count).ToArray());
    }

    [Fact]
    public async Task Update_Status_Disabled_Revokes_Sessions()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        var session = await h.SeedSessionAsync(seeded.Id);
        var dto = await h.Service.GetAsync(seeded.Id, h.Admin);

        var updated = await h.Service.UpdateAsync(seeded.Id, Edit(dto, status: "Disabled"), h.Admin);

        Assert.Equal("Disabled", updated.Status);
        Assert.True((await h.Sessions.FindByTokenHashAsync(session.TokenHash))!.Revoked);
        Assert.Contains("User Disabled", await h.ActionsAsync());
    }

    [Fact]
    public async Task Update_Status_Is_Ignored_For_Invited_User()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        var updated = await h.Service.UpdateAsync(created.Id, Edit(created, status: "Disabled"), h.Admin);
        Assert.Equal("Invited", updated.Status);
    }

    [Fact]
    public async Task Last_Admin_Cannot_Be_Disabled_Deleted_Or_Demoted()
    {
        var h = new Harness();
        var admin = await h.SeedActiveAsync("Only Admin", "admin@contoso.example", Role(UserRole.TenantAdmin));
        var dto = await h.Service.GetAsync(admin.Id, h.Admin);

        Assert.Equal(UserMessages.LastActiveTenantAdmin, await Conflict(() => h.Service.DisableAsync(admin.Id, h.Admin)));
        Assert.Equal(UserMessages.LastActiveTenantAdmin, await Conflict(() => h.Service.DeleteAsync(admin.Id, h.Admin)));
        Assert.Equal(UserMessages.LastActiveTenantAdmin, await Conflict(() => h.Service.UpdateAsync(admin.Id, Edit(dto, roles: new[] { R("DocumentProcessor") }), h.Admin)));

        var renamed = await h.Service.UpdateAsync(admin.Id, Edit(dto, name: "Still Admin"), h.Admin);
        Assert.Equal("Still Admin", renamed.Name);
    }

    [Fact]
    public async Task Second_Active_Admin_Allows_Disabling_The_First()
    {
        var h = new Harness();
        var first = await h.SeedActiveAsync("Admin One", "one@contoso.example", Role(UserRole.TenantAdmin));
        await h.SeedActiveAsync("Admin Two", "two@contoso.example", Role(UserRole.TenantAdmin));
        Assert.Equal("Disabled", (await h.Service.DisableAsync(first.Id, h.Admin)).Status);
    }

    [Fact]
    public async Task Invited_Admin_Does_Not_Count_As_Active()
    {
        var h = new Harness();
        var active = await h.SeedActiveAsync("Admin One", "one@contoso.example", Role(UserRole.TenantAdmin));
        await h.Service.CreateAsync(NewUser("two@contoso.example", R("TenantAdmin")), h.Admin);
        Assert.Equal(UserMessages.LastActiveTenantAdmin, await Conflict(() => h.Service.DisableAsync(active.Id, h.Admin)));
    }

    [Fact]
    public async Task Admin_Cannot_Disable_Or_Delete_Self()
    {
        var h = new Harness();
        await h.SeedActiveAsync("Other Admin", "other@contoso.example", Role(UserRole.TenantAdmin));
        var self = await h.SeedActiveAsync("Self Admin", "self@contoso.example", Role(UserRole.TenantAdmin));
        var actor = new AdminActor(self.Id, self.Name);
        Assert.Equal(UserMessages.CannotChangeOwnAccess, await Conflict(() => h.Service.DisableAsync(self.Id, actor)));
        Assert.Equal(UserMessages.CannotChangeOwnAccess, await Conflict(() => h.Service.DeleteAsync(self.Id, actor)));
    }

    [Fact]
    public async Task Disable_Invited_User_Is_A_Conflict()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        Assert.Equal(UserMessages.DisableOnlyActive, await Conflict(() => h.Service.DisableAsync(created.Id, h.Admin)));
    }

    [Fact]
    public async Task Enable_Active_User_Is_A_Conflict()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        Assert.Equal(UserMessages.EnableOnlyDisabled, await Conflict(() => h.Service.EnableAsync(seeded.Id, h.Admin)));
    }

    [Fact]
    public async Task Enable_Disabled_User_Returns_Active()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        await h.Service.DisableAsync(seeded.Id, h.Admin);
        Assert.Equal("Active", (await h.Service.EnableAsync(seeded.Id, h.Admin)).Status);
        Assert.Contains("User Enabled", await h.ActionsAsync());
    }

    [Fact]
    public async Task Resend_Issues_New_Token_And_Expiry()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        h.Clock.Now = Now.AddDays(20);
        Assert.Equal("Expired", (await h.Service.GetAsync(created.Id, h.Admin)).Status);

        var resent = await h.Service.ResendInvitationAsync(created.Id, h.Admin);

        Assert.Equal("Invited", resent.Status);
        Assert.Equal(h.Clock.Now.AddDays(14), resent.InvitationExpiresOn);
        Assert.Contains("Invitation Resent: marco@contoso.example", await h.ActionsAsync());
    }

    [Fact]
    public async Task Resend_For_Active_User_Is_A_Conflict()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        Assert.Equal(UserMessages.ResendOnlyInvited, await Conflict(() => h.Service.ResendInvitationAsync(seeded.Id, h.Admin)));
    }

    [Fact]
    public async Task Invitation_Link_Returns_A_Fresh_Working_Link()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(NewUser(), h.Admin);
        var link = await h.Service.CreateInvitationLinkAsync(created.Id, h.Admin);
        var token = QueryHelpers.ParseQuery(new Uri(link.AcceptUrl).Query)["token"].ToString();

        Assert.StartsWith("https://idp.example/accept-invitation?token=", link.AcceptUrl);
        Assert.Equal(Now.AddDays(14), link.ExpiresOn);
        Assert.NotNull(await h.Users.FindByInvitationTokenHashAsync(new SecureTokenService().Hash(token)));
    }

    [Fact]
    public async Task Invitation_Link_For_Active_User_Is_A_Conflict()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        Assert.Equal(UserMessages.ResendOnlyInvited, await Conflict(() => h.Service.CreateInvitationLinkAsync(seeded.Id, h.Admin)));
    }

    [Fact]
    public async Task Delete_Hides_User_Revokes_Sessions_And_Audits()
    {
        var h = new Harness();
        var seeded = await h.SeedActiveAsync("Dev One", "dev@contoso.example", Role(UserRole.DocumentProcessor));
        var session = await h.SeedSessionAsync(seeded.Id);

        await h.Service.DeleteAsync(seeded.Id, h.Admin);

        Assert.DoesNotContain(await h.Service.ListAsync(h.Admin), u => u.Id == seeded.Id);
        Assert.True((await h.Sessions.FindByTokenHashAsync(session.TokenHash))!.Revoked);
        var deleted = (await h.Events.ListAsync(Tenant, null, 1, 100)).Items.First(e => e.Action == "User Deleted");
        Assert.Equal("Dev One", deleted.TargetName);
    }

    [Fact]
    public async Task Missing_User_Throws_Not_Found()
    {
        var h = new Harness();
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.GetAsync(id, h.Admin));
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.UpdateAsync(id, new UpdateUserRequest { Name = "A", Email = "a@b.co", Roles = new[] { R("SchemaDesigner") } }, h.Admin));
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.DisableAsync(id, h.Admin));
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.EnableAsync(id, h.Admin));
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.ResendInvitationAsync(id, h.Admin));
        await Assert.ThrowsAsync<UserNotFoundException>(() => h.Service.DeleteAsync(id, h.Admin));
    }

    [Fact]
    public async Task List_Is_Sorted_By_Name_Then_Email()
    {
        var h = new Harness();
        await h.SeedActiveAsync("bob", "b@contoso.example", Role(UserRole.DocumentProcessor));
        await h.SeedActiveAsync("alice", "a2@contoso.example", Role(UserRole.DocumentProcessor));
        await h.SeedActiveAsync("Alice", "a1@contoso.example", Role(UserRole.DocumentProcessor));

        var list = await h.Service.ListAsync(h.Admin);
        Assert.Equal(new[] { "a1@contoso.example", "a2@contoso.example", "b@contoso.example" }, list.Select(u => u.Email).ToArray());
    }

    [Fact]
    public async Task List_Marks_The_Caller_Row()
    {
        var h = new Harness();
        var self = await h.SeedActiveAsync("Self", "self@contoso.example", Role(UserRole.TenantAdmin));
        var row = (await h.Service.ListAsync(new AdminActor(self.Id, self.Name))).Single(u => u.Id == self.Id);
        Assert.DoesNotContain("Disable", row.AllowedActions);
        Assert.DoesNotContain("Delete", row.AllowedActions);
    }
}
