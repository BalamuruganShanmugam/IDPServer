# S-010-IMPL Server (bold-idp-server) — Part 7 of 8: Unit tests

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 7 creates the unit tests. They use real in-memory parts, a fixed clock and a small fake SMTP server on localhost.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `tests/BoldIdp.UnitTests/Identity/IdentityTestSupport.cs` | CREATE | 32 |
| 2 | `tests/BoldIdp.UnitTests/Identity/UserRulesTests.cs` | CREATE | 172 |
| 3 | `tests/BoldIdp.UnitTests/Identity/TenantUserTests.cs` | CREATE | 245 |
| 4 | `tests/BoldIdp.UnitTests/Identity/IdentityInfrastructureTests.cs` | CREATE | 148 |
| 5 | `tests/BoldIdp.UnitTests/Identity/AdminAuditTests.cs` | CREATE | 125 |
| 6 | `tests/BoldIdp.UnitTests/Identity/UserAdministrationServiceTests.cs` | CREATE | 484 |
| 7 | `tests/BoldIdp.UnitTests/Identity/AuthServiceTests.cs` | CREATE | 258 |
| 8 | `tests/BoldIdp.UnitTests/Identity/PasswordResetServiceTests.cs` | CREATE | 199 |
| 9 | `tests/BoldIdp.UnitTests/Identity/SmtpInvitationEmailSenderTests.cs` | CREATE | 177 |

---

### 1. CREATE `tests/BoldIdp.UnitTests/Identity/IdentityTestSupport.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **32 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;

namespace BoldIdp.UnitTests.Identity;

internal sealed class FixedClock : TimeProvider
{
    public FixedClock(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class IdentityTestSupport
{
    public static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly DateTimeOffset Now = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    public static RoleAssignment Role(UserRole role, bool allSchemas = true, params string[] schemaIds) => new(role, allSchemas, schemaIds);

    /// <summary>An Invited user whose invitation was issued at <see cref="Now"/>.</summary>
    public static TenantUser Invited(string name = "Marco Ortiz", string email = "marco@contoso.example", params RoleAssignment[] roles)
    {
        var user = TenantUser.CreateInvited(Tenant, name, email, roles.Length == 0 ? new[] { Role(UserRole.DocumentProcessor) } : roles, Now);
        user.IssueInvitation("hash-1", Now);
        return user;
    }

    /// <summary>An Active user (bootstrap path).</summary>
    public static TenantUser Active(string name = "Asha Verma", string email = "asha@contoso.example", params RoleAssignment[] roles) =>
        TenantUser.CreateActive(Tenant, name, email, roles.Length == 0 ? new[] { Role(UserRole.TenantAdmin) } : roles, "pw-hash", Now);
}
~~~~

---

### 2. CREATE `tests/BoldIdp.UnitTests/Identity/UserRulesTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **172 lines**.

~~~~csharp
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
~~~~

---

### 3. CREATE `tests/BoldIdp.UnitTests/Identity/TenantUserTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **245 lines**.

~~~~csharp
using BoldIdp.Domain.Identity;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class TenantUserTests
{
    [Fact]
    public void CreateInvited_Trims_Name_And_Normalizes_Email()
    {
        var user = TenantUser.CreateInvited(Tenant, "  Marco Ortiz ", " Marco@Contoso.Example", new[] { Role(UserRole.DocumentProcessor) }, Now);
        Assert.Equal("Marco Ortiz", user.Name);
        Assert.Equal("Marco@Contoso.Example", user.Email);
        Assert.Equal("marco@contoso.example", user.NormalizedEmail);
        Assert.Equal(UserStatus.Invited, user.Status);
    }

    [Fact]
    public void CreateInvited_Throws_All_Validation_Errors_Together()
    {
        var ex = Assert.Throws<UserValidationException>(() =>
            TenantUser.CreateInvited(Tenant, new string('a', 101), "bad", Array.Empty<RoleAssignment>(), Now));
        var fields = ex.Errors.Select(e => e.Field).ToArray();
        Assert.Contains("name", fields);
        Assert.Contains("email", fields);
        Assert.Contains("roles", fields);
    }

    [Fact]
    public void IssueInvitation_Sets_14_Day_Expiry()
    {
        var user = Invited();
        Assert.Equal(Now.AddDays(14), user.InvitationExpiresOn);
        Assert.Equal("hash-1", user.InvitationTokenHash);
    }

    [Fact]
    public void DisplayStatus_Is_Invited_Until_Expiry_And_Expired_After()
    {
        var user = Invited();
        Assert.Equal("Invited", user.DisplayStatus(Now.AddDays(14)));
        Assert.Equal("Expired", user.DisplayStatus(Now.AddDays(14).AddSeconds(1)));
    }

    [Fact]
    public void IssueInvitation_Again_Replaces_Token_And_Expiry()
    {
        var user = Invited();
        user.IssueInvitation("hash-2", Now.AddDays(20));
        Assert.Equal("hash-2", user.InvitationTokenHash);
        Assert.Equal(Now.AddDays(34), user.InvitationExpiresOn);
        Assert.Equal("Invited", user.DisplayStatus(Now.AddDays(20)));
    }

    [Fact]
    public void IssueInvitation_On_Active_User_Is_A_Conflict()
    {
        var ex = Assert.Throws<UserConflictException>(() => Active().IssueInvitation("h", Now));
        Assert.Equal("Invitations can only be resent to invited users.", ex.Message);
    }

    [Fact]
    public void AcceptInvitation_Sets_Password_And_Accepted()
    {
        var user = Invited();
        user.AcceptInvitation("pw", Now.AddHours(1));
        Assert.Equal(UserStatus.Accepted, user.Status);
        Assert.Equal("pw", user.PasswordHash);
        Assert.Null(user.InvitationTokenHash);
        Assert.Equal(Now.AddHours(1), user.AcceptedOn);
    }

    [Fact]
    public void AcceptInvitation_After_Expiry_Is_Rejected()
    {
        var ex = Assert.Throws<UserConflictException>(() => Invited().AcceptInvitation("pw", Now.AddDays(15)));
        Assert.Equal(UserMessages.InvitationInvalid, ex.Message);
    }

    [Fact]
    public void RecordSuccessfulLogin_Moves_Accepted_To_Active()
    {
        var user = Invited();
        user.AcceptInvitation("pw", Now);
        user.RecordSuccessfulLogin(Now.AddMinutes(5));
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(Now.AddMinutes(5), user.LastLoginOn);
    }

    [Fact]
    public void Disable_From_Active_And_Accepted()
    {
        var active = Active();
        active.Disable(Now);
        Assert.Equal(UserStatus.Disabled, active.Status);

        var accepted = Invited();
        accepted.AcceptInvitation("pw", Now);
        accepted.Disable(Now);
        Assert.Equal(UserStatus.Disabled, accepted.Status);
    }

    [Fact]
    public void Disable_From_Invited_Is_A_Conflict() =>
        Assert.Equal(UserMessages.DisableOnlyActive, Assert.Throws<UserConflictException>(() => Invited().Disable(Now)).Message);

    [Fact]
    public void Enable_From_Disabled_Returns_Active()
    {
        var user = Active();
        user.Disable(Now);
        user.Enable(Now);
        Assert.Equal(UserStatus.Active, user.Status);
    }

    [Fact]
    public void Enable_From_Active_Is_A_Conflict() =>
        Assert.Equal(UserMessages.EnableOnlyDisabled, Assert.Throws<UserConflictException>(() => Active().Enable(Now)).Message);

    [Fact]
    public void UpdateProfile_Changes_Email_While_Invited()
    {
        var user = Invited();
        var change = user.UpdateProfile("Marco Ortiz", "marco2@contoso.example", Now);
        Assert.True(change.EmailChanged);
        Assert.Equal("marco2@contoso.example", user.Email);
    }

    [Fact]
    public void UpdateProfile_Rejects_Email_Change_After_Acceptance()
    {
        var ex = Assert.Throws<UserValidationException>(() => Active().UpdateProfile("Asha Verma", "other@contoso.example", Now));
        var error = Assert.Single(ex.Errors);
        Assert.Equal("email", error.Field);
        Assert.Equal(UserMessages.EmailLockedAfterAcceptance, error.Message);
    }

    [Fact]
    public void UpdateProfile_Allows_Name_Change_After_Acceptance()
    {
        var change = Active().UpdateProfile("Asha V.", "asha@contoso.example", Now);
        Assert.True(change.NameChanged);
        Assert.False(change.EmailChanged);
    }

    [Fact]
    public void ReplaceRoles_Validates_And_Normalizes()
    {
        var user = Active();
        var ex = Assert.Throws<UserValidationException>(() => user.ReplaceRoles(Array.Empty<RoleAssignment>(), Now));
        Assert.Equal(UserMessages.PickAtLeastOneRole, Assert.Single(ex.Errors).Message);

        user.ReplaceRoles(new[] { Role(UserRole.SchemaDesigner, false, "x"), Role(UserRole.TenantAdmin) }, Now);
        Assert.Equal(new[] { UserRole.TenantAdmin, UserRole.SchemaDesigner }, user.Roles.Select(r => r.Role).ToArray());
        Assert.True(user.Roles[1].AllSchemas);
    }

    [Fact]
    public void AllowedActions_Follow_Status()
    {
        var invited = Invited();
        Assert.Equal(new[] { "Edit", "ResendInvite", "Delete" }, invited.AllowedActions(Now, false).ToArray());
        Assert.Equal(new[] { "Edit", "ResendInvite", "Delete" }, invited.AllowedActions(Now.AddDays(20), false).ToArray());

        var accepted = Invited();
        accepted.AcceptInvitation("pw", Now);
        Assert.Equal(new[] { "Edit", "ResetPassword", "Disable", "Delete" }, accepted.AllowedActions(Now, false).ToArray());

        var active = Active();
        Assert.Equal(new[] { "Edit", "ResetPassword", "Disable", "Delete" }, active.AllowedActions(Now, false).ToArray());

        active.Disable(Now);
        Assert.Equal(new[] { "Edit", "Enable", "Delete" }, active.AllowedActions(Now, false).ToArray());
    }

    [Fact]
    public void AllowedActions_For_Self_Remove_Disable_And_Delete()
    {
        Assert.Equal(new[] { "Edit", "ResetPassword" }, Active().AllowedActions(Now, true).ToArray());
        Assert.Equal(new[] { "Edit", "ResendInvite" }, Invited().AllowedActions(Now, true).ToArray());
    }

    [Fact]
    public void Password_Reset_Link_Works_Until_Expiry_And_Only_Once()
    {
        var user = Active();
        user.IssuePasswordReset("r1", Now, TimeSpan.FromHours(1));
        Assert.True(user.HasValidPasswordReset(Now.AddMinutes(59)));
        Assert.False(user.HasValidPasswordReset(Now.AddMinutes(61)));

        user.ResetPassword("new-hash", Now.AddMinutes(30));
        Assert.Equal("new-hash", user.PasswordHash);
        Assert.Null(user.PasswordResetTokenHash);
        Assert.Throws<UserConflictException>(() => user.ResetPassword("again", Now.AddMinutes(31)));
    }

    [Fact]
    public void Password_Reset_Replaces_The_Older_Link()
    {
        var user = Active();
        user.IssuePasswordReset("r1", Now, TimeSpan.FromHours(1));
        user.IssuePasswordReset("r2", Now.AddMinutes(5), TimeSpan.FromHours(24));
        Assert.Equal("r2", user.PasswordResetTokenHash);
        Assert.Equal(Now.AddMinutes(5).AddHours(24), user.PasswordResetExpiresOn);
    }

    [Fact]
    public void Password_Reset_Is_Only_For_Users_With_A_Password()
    {
        Assert.Equal(UserMessages.ResetOnlyActive, Assert.Throws<UserConflictException>(() => Invited().IssuePasswordReset("r", Now, TimeSpan.FromHours(1))).Message);
        var disabled = Active();
        disabled.Disable(Now);
        Assert.Throws<UserConflictException>(() => disabled.IssuePasswordReset("r", Now, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Disabling_Cancels_An_Open_Reset_Link()
    {
        var user = Active();
        user.IssuePasswordReset("r1", Now, TimeSpan.FromHours(1));
        user.Disable(Now);
        Assert.Null(user.PasswordResetTokenHash);
        Assert.False(user.HasValidPasswordReset(Now));
    }

    [Fact]
    public void Reset_Request_Cooldown_Is_One_Minute()
    {
        var user = Active();
        user.IssuePasswordReset("r1", Now, TimeSpan.FromHours(1));
        Assert.True(user.PasswordResetRecentlyIssued(Now.AddSeconds(59)));
        Assert.False(user.PasswordResetRecentlyIssued(Now.AddSeconds(61)));
    }

    [Fact]
    public void MarkDeleted_Hides_From_SignIn()
    {
        var user = Active();
        user.MarkDeleted(Now);
        Assert.False(user.CanSignIn);
        Assert.False(user.IsActiveTenantAdmin);
        Assert.True(user.IsDeleted);
    }
}
~~~~

---

### 4. CREATE `tests/BoldIdp.UnitTests/Identity/IdentityInfrastructureTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **148 lines**.

~~~~csharp
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class IdentityInfrastructureTests
{
    private static Pbkdf2PasswordHasher Hasher() => new(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));

    [Fact]
    public void Password_Hash_Verifies_The_Same_Password_Only()
    {
        var hasher = Hasher();
        var hash = hasher.Hash("abc12345");
        Assert.True(hasher.Verify("abc12345", hash));
        Assert.False(hasher.Verify("abc12346", hash));
    }

    [Fact]
    public void Password_Hash_Uses_Prefix_Iterations_And_Random_Salt()
    {
        var hasher = Hasher();
        var first = hasher.Hash("abc12345");
        Assert.StartsWith("pbkdf2-sha256.1000.", first);
        Assert.NotEqual(first, hasher.Hash("abc12345"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("pbkdf2-sha256.abc.x.y")]
    [InlineData("pbkdf2-sha256.1000.!!!.###")]
    public void Password_Verify_Returns_False_For_Malformed_Hash(string hash) =>
        Assert.False(Hasher().Verify("abc12345", hash));

    [Fact]
    public void Token_Is_43_Base64Url_Characters()
    {
        var token = new SecureTokenService().Create().Token;
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain("+", token);
        Assert.DoesNotContain("/", token);
        Assert.DoesNotContain("=", token);
    }

    [Fact]
    public void Token_Hash_Is_Lowercase_Sha256_Hex()
    {
        var tokens = new SecureTokenService();
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", tokens.Hash("abc"));
        var created = tokens.Create();
        Assert.Equal(tokens.Hash(created.Token), created.Hash);
    }

    [Fact]
    public async Task User_Repository_Finds_By_Id_Email_And_Token()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        await repository.SaveAsync(user);

        Assert.Same(user, await repository.GetAsync(Tenant, user.Id));
        Assert.Same(user, await repository.FindByEmailAsync(Tenant, "marco@contoso.example"));
        Assert.Same(user, await repository.FindByInvitationTokenHashAsync("hash-1"));
    }

    [Fact]
    public async Task User_Repository_Hides_Deleted_Users()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        user.MarkDeleted(Now);
        await repository.SaveAsync(user);

        Assert.Null(await repository.GetAsync(Tenant, user.Id));
        Assert.Null(await repository.FindByEmailAsync(Tenant, "marco@contoso.example"));
        Assert.Null(await repository.FindByInvitationTokenHashAsync("hash-1"));
        Assert.Empty(await repository.ListAsync(Tenant));
    }

    [Fact]
    public async Task User_Repository_Isolates_Tenants()
    {
        var repository = new InMemoryTenantUserRepository();
        var user = Invited();
        await repository.SaveAsync(user);
        Assert.Null(await repository.GetAsync(Guid.NewGuid(), user.Id));
    }

    [Fact]
    public async Task Session_Store_Revokes_One_And_All()
    {
        var store = new InMemoryAuthSessionStore();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var a1 = new AuthSession(Guid.NewGuid(), Tenant, userA, "a1", Now, Now.AddHours(8), false);
        var a2 = new AuthSession(Guid.NewGuid(), Tenant, userA, "a2", Now, Now.AddHours(8), false);
        var b1 = new AuthSession(Guid.NewGuid(), Tenant, userB, "b1", Now, Now.AddHours(8), false);
        await store.SaveAsync(a1);
        await store.SaveAsync(a2);
        await store.SaveAsync(b1);

        await store.RevokeAsync(a1.Id);
        Assert.True((await store.FindByTokenHashAsync("a1"))!.Revoked);
        Assert.False((await store.FindByTokenHashAsync("a2"))!.Revoked);

        await store.RevokeAllForUserAsync(userA);
        Assert.True((await store.FindByTokenHashAsync("a2"))!.Revoked);
        Assert.False((await store.FindByTokenHashAsync("b1"))!.Revoked);
    }

    [Fact]
    public async Task Mutation_Gate_Serializes_Callers()
    {
        var gate = new UserMutationGate();
        var first = await gate.EnterAsync();
        var second = gate.EnterAsync();
        await Task.Delay(50);
        Assert.False(second.IsCompleted);

        first.Dispose();
        var completed = await Task.WhenAny(second, Task.Delay(1000));
        Assert.Same(second, completed);
        (await second).Dispose();
    }

    [Fact]
    public async Task Logging_Sender_Stores_Email_In_Outbox()
    {
        var outbox = new InMemoryInvitationOutbox();
        var sender = new LoggingInvitationEmailSender(outbox, NullLogger<LoggingInvitationEmailSender>.Instance);
        var email = InvitationEmailComposer.Compose("marco@contoso.example", "Marco", "Asha", "https://idp.example/accept-invitation?token=t", Now.AddDays(14));
        await sender.SendAsync(email);
        Assert.Same(email, outbox.LatestFor("MARCO@contoso.example"));
    }

    [Theory]
    [InlineData("", "http://localhost:5173")]
    [InlineData("https://idp.example/ ", "https://idp.example")]
    [InlineData("https://idp.example/", "https://idp.example")]
    public void Invitation_Base_Url_Defaults_And_Trims(string configured, string expected) =>
        Assert.Equal(expected, new IdentitySettings { InvitationBaseUrl = configured }.EffectiveInvitationBaseUrl);
}
~~~~

---

### 5. CREATE `tests/BoldIdp.UnitTests/Identity/AdminAuditTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **125 lines**.

~~~~csharp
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
~~~~

---

### 6. CREATE `tests/BoldIdp.UnitTests/Identity/UserAdministrationServiceTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **484 lines**.

~~~~csharp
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
~~~~

---

### 7. CREATE `tests/BoldIdp.UnitTests/Identity/AuthServiceTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **258 lines**.

~~~~csharp
using BoldIdp.Application;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class AuthServiceTests
{
    private const string Password = "Passw0rd1";

    private readonly FixedClock _clock = new(Now);
    private readonly InMemoryTenantUserRepository _users = new();
    private readonly InMemoryAuthSessionStore _sessions = new();
    private readonly InMemoryAdminAuditEventRepository _events = new();
    private readonly SecureTokenService _tokens = new();
    private readonly Pbkdf2PasswordHasher _hasher = new(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));
    private readonly AuthService _auth;

    public AuthServiceTests()
    {
        var tenant = new DefaultTenantProvider();
        var audit = new AdminAuditLog(_events, tenant, _clock, NullLogger<AdminAuditLog>.Instance);
        _auth = new AuthService(_users, _sessions, _hasher, _tokens, audit, new UserMutationGate(), tenant,
            Options.Create(new IdentitySettings()), _clock, NullLogger<AuthService>.Instance);
    }

    private async Task<TenantUser> SeedActiveAsync(string email = "asha@contoso.example", params UserRole[] roles)
    {
        var user = TenantUser.CreateActive(Tenant, "Asha Verma", email,
            (roles.Length == 0 ? new[] { UserRole.TenantAdmin } : roles).Select(r => Role(r)), _hasher.Hash(Password), _clock.Now);
        await _users.SaveAsync(user);
        return user;
    }

    private async Task<(TenantUser User, string Token)> SeedInvitedAsync(string email = "marco@contoso.example")
    {
        var user = TenantUser.CreateInvited(Tenant, "Marco Ortiz", email, new[] { Role(UserRole.ManualReviewOperator) }, _clock.Now);
        var token = _tokens.Create().Token;
        user.IssueInvitation(_tokens.Hash(token), _clock.Now);
        await _users.SaveAsync(user);
        return (user, token);
    }

    private Task<LoginResponse> Login(string email, string password = Password) =>
        _auth.LoginAsync(new LoginRequest { Email = email, Password = password });

    private async Task<AdminAuditEvent> LastEventAsync() => (await _events.ListAsync(Tenant, null, 1, 1)).Items.Single();

    public static TheoryData<UserRole, string[]> RolePermissions => new()
    {
        { UserRole.TenantAdmin, new[] { "Admin.Audit.Read", "Admin.Users.Manage", "Review.Assign", "Review.Audit.Read", "Review.ForceUnlock", "Review.Manage", "Review.Read", "Review.Work", "Schema.Manage", "Schema.Read" } },
        { UserRole.SchemaDesigner, new[] { "Schema.Manage", "Schema.Read" } },
        { UserRole.DocumentProcessor, Array.Empty<string>() },
        { UserRole.ManualReviewOperator, new[] { "Review.Read", "Review.Work" } },
        { UserRole.ProcessingSupervisor, new[] { "Review.Assign", "Review.Audit.Read", "Review.Read", "Review.Work" } },
    };

    [Theory]
    [MemberData(nameof(RolePermissions))]
    public void Permissions_Per_Role_Match_Master_Spec(UserRole role, string[] expected) =>
        Assert.Equal(expected, RolePermissionMap.PermissionsFor(new[] { role }).ToArray());

    [Fact]
    public void Permissions_Are_The_Union_Of_Roles() =>
        Assert.Equal(4, RolePermissionMap.PermissionsFor(new[] { UserRole.ManualReviewOperator, UserRole.SchemaDesigner }).Distinct().Count());

    [Fact]
    public void Session_User_Primary_Role_Uses_Priority()
    {
        var user = TenantUser.CreateActive(Tenant, "Dev", "dev@contoso.example",
            new[] { Role(UserRole.DocumentProcessor), Role(UserRole.ProcessingSupervisor) }, "x", Now);
        var dto = SessionUserDto.From(user);
        Assert.Equal("ProcessingSupervisor", dto.Role);
        Assert.Equal(new[] { "DocumentProcessor", "ProcessingSupervisor" }, dto.Roles.ToArray());
        Assert.Equal("Default tenant", dto.TenantName);
    }

    [Fact]
    public async Task Login_Succeeds_Creates_Session_And_Audits()
    {
        await SeedActiveAsync();
        var response = await Login("asha@contoso.example");

        Assert.Equal(43, response.AccessToken.Length);
        Assert.Equal(Now.AddHours(8), response.ExpiresOn);
        Assert.NotNull(await _sessions.FindByTokenHashAsync(_tokens.Hash(response.AccessToken)));
        Assert.Equal("Login Success", (await LastEventAsync()).Action);
    }

    [Fact]
    public async Task Login_Is_Case_Insensitive_On_Email()
    {
        await SeedActiveAsync();
        Assert.NotNull(await Login("ASHA@Contoso.Example"));
    }

    [Fact]
    public async Task Login_Moves_Accepted_User_To_Active()
    {
        var (user, token) = await SeedInvitedAsync();
        await _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = Password, ConfirmPassword = Password });
        await Login("marco@contoso.example");

        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.Equal(UserStatus.Active, stored.Status);
        Assert.Equal(Now, stored.LastLoginOn);
    }

    [Fact]
    public async Task Login_Wrong_Password_Fails_And_Audits()
    {
        await SeedActiveAsync();
        var ex = await Assert.ThrowsAsync<LoginFailedException>(() => Login("asha@contoso.example", "wrong1234"));
        Assert.Equal("Email or password is incorrect.", ex.Message);

        var e = await LastEventAsync();
        Assert.Equal("Login Failure", e.Action);
        Assert.Equal("Incorrect password", e.Details);
        Assert.Equal("Asha Verma", e.ActorName);
    }

    [Fact]
    public async Task Login_Unknown_Email_Audits_Unknown_User()
    {
        await Assert.ThrowsAsync<LoginFailedException>(() => Login("nobody@contoso.example"));
        var e = await LastEventAsync();
        Assert.Equal("Login Failure", e.Action);
        Assert.Equal("Unknown user", e.ActorName);
        Assert.Equal("", e.TargetName);
        Assert.Equal("Unknown email", e.Details);
    }

    [Fact]
    public async Task Login_Invited_Or_Disabled_User_Fails_As_Not_Active()
    {
        await SeedInvitedAsync();
        var invited = await Assert.ThrowsAsync<LoginFailedException>(() => Login("marco@contoso.example"));
        Assert.Equal(UserMessages.LoginFailed, invited.Message);
        Assert.Equal("Account not active", (await LastEventAsync()).Details);

        var active = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        active.Disable(Now);
        await _users.SaveAsync(active);
        await Assert.ThrowsAsync<LoginFailedException>(() => Login("dis@contoso.example"));
        Assert.Equal("Account not active", (await LastEventAsync()).Details);
    }

    [Fact]
    public async Task Login_Empty_Fields_Is_Validation_Error()
    {
        var ex = await Assert.ThrowsAsync<UserValidationException>(() => Login("", ""));
        var error = Assert.Single(ex.Errors);
        Assert.Equal("general", error.Field);
        Assert.Equal(UserMessages.LoginFailed, error.Message);
    }

    [Fact]
    public async Task Authenticate_Returns_User_For_Valid_Token()
    {
        var user = await SeedActiveAsync();
        var response = await Login("asha@contoso.example");
        var result = await _auth.AuthenticateAsync(response.AccessToken);
        Assert.Equal(user.Id, result!.Value.User.Id);
    }

    [Fact]
    public async Task Authenticate_Rejects_Expired_Revoked_Disabled_Deleted()
    {
        await SeedActiveAsync();
        var expired = await Login("asha@contoso.example");
        _clock.Now = Now.AddHours(8).AddSeconds(1);
        Assert.Null(await _auth.AuthenticateAsync(expired.AccessToken));
        _clock.Now = Now;

        var revoked = await Login("asha@contoso.example");
        var session = (await _auth.AuthenticateAsync(revoked.AccessToken))!.Value.Session;
        await _auth.LogoutAsync(session.Id);
        Assert.Null(await _auth.AuthenticateAsync(revoked.AccessToken));

        var disabledUser = await SeedActiveAsync("dis@contoso.example", UserRole.DocumentProcessor);
        var disabled = await Login("dis@contoso.example");
        disabledUser.Disable(Now);
        await _users.SaveAsync(disabledUser);
        Assert.Null(await _auth.AuthenticateAsync(disabled.AccessToken));

        var deletedUser = await SeedActiveAsync("del@contoso.example", UserRole.DocumentProcessor);
        var deleted = await Login("del@contoso.example");
        deletedUser.MarkDeleted(Now);
        await _users.SaveAsync(deletedUser);
        Assert.Null(await _auth.AuthenticateAsync(deleted.AccessToken));

        Assert.Null(await _auth.AuthenticateAsync("unknown-token"));
    }

    [Fact]
    public async Task Inspect_Reports_Valid_Expired_And_Invalid()
    {
        var (_, token) = await SeedInvitedAsync();

        var valid = await _auth.InspectInvitationAsync(token);
        Assert.Equal("Valid", valid.Status);
        Assert.Equal("Marco Ortiz", valid.Name);
        Assert.Equal("marco@contoso.example", valid.Email);

        _clock.Now = Now.AddDays(15);
        Assert.Equal("Expired", (await _auth.InspectInvitationAsync(token)).Status);

        var invalid = await _auth.InspectInvitationAsync(_tokens.Create().Token);
        Assert.Equal("Invalid", invalid.Status);
        Assert.Null(invalid.Name);
        Assert.Null(invalid.Email);
        Assert.Equal("Invalid", (await _auth.InspectInvitationAsync(" ")).Status);
    }

    [Fact]
    public async Task Accept_Sets_Password_And_Accepted()
    {
        var (user, token) = await SeedInvitedAsync();
        await _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = Password, ConfirmPassword = Password });

        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.Equal(UserStatus.Accepted, stored.Status);
        Assert.True(_hasher.Verify(Password, stored.PasswordHash!));
        Assert.Null(await _users.FindByInvitationTokenHashAsync(_tokens.Hash(token)));
    }

    [Fact]
    public async Task Accept_Returns_Password_Errors_Together()
    {
        var (_, token) = await SeedInvitedAsync();
        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = "short", ConfirmPassword = "other" }));
        Assert.Equal(new[]
        {
            new UserValidationError("password", UserMessages.PasswordPolicy),
            new UserValidationError("confirmPassword", UserMessages.PasswordsDoNotMatch),
        }, ex.Errors.ToArray());
    }

    [Fact]
    public async Task Accept_Expired_Or_Unknown_Token_Returns_Only_Token_Error()
    {
        var (_, token) = await SeedInvitedAsync();
        _clock.Now = Now.AddDays(15);
        var expired = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = "short", ConfirmPassword = "x" }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.InvitationInvalid) }, expired.Errors.ToArray());

        var unknown = await Assert.ThrowsAsync<UserValidationException>(() =>
            _auth.AcceptInvitationAsync(new AcceptInvitationRequest { Token = "nope", Password = Password, ConfirmPassword = Password }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.InvitationInvalid) }, unknown.Errors.ToArray());
    }
}
~~~~

---

### 8. CREATE `tests/BoldIdp.UnitTests/Identity/PasswordResetServiceTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **199 lines**.

~~~~csharp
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

public sealed class PasswordResetServiceTests
{
    private const string OldPassword = "OldPassw0rd";
    private const string NewPassword = "NewPassw0rd";

    private readonly FixedClock _clock = new(Now);
    private readonly InMemoryTenantUserRepository _users = new();
    private readonly InMemoryAuthSessionStore _sessions = new();
    private readonly InMemoryAdminAuditEventRepository _events = new();
    private readonly InMemoryInvitationOutbox _outbox = new();
    private readonly SecureTokenService _tokens = new();
    private readonly Pbkdf2PasswordHasher _hasher = new(Options.Create(new IdentitySettings { PasswordIterations = 1_000 }));
    private readonly PasswordResetService _resets;
    private readonly UserAdministrationService _admin;
    private readonly AdminActor _adminActor = new(Guid.NewGuid(), "Asha Verma");

    public PasswordResetServiceTests()
    {
        var tenant = new DefaultTenantProvider();
        var audit = new AdminAuditLog(_events, tenant, _clock, NullLogger<AdminAuditLog>.Instance);
        var sender = new LoggingInvitationEmailSender(_outbox, NullLogger<LoggingInvitationEmailSender>.Instance);
        var settings = Options.Create(new IdentitySettings { InvitationBaseUrl = "https://idp.example" });
        var gate = new UserMutationGate();
        _resets = new PasswordResetService(_users, _sessions, _hasher, _tokens, sender, audit, gate, tenant, settings, _clock, NullLogger<PasswordResetService>.Instance);
        _admin = new UserAdministrationService(_users, _sessions, _tokens, sender, new NoSchemas(), audit, gate, tenant, settings, _clock, NullLogger<UserAdministrationService>.Instance);
    }

    private sealed class NoSchemas : ISchemaOptionsSource
    {
        public Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SchemaOption>>(Array.Empty<SchemaOption>());
    }

    private async Task<TenantUser> SeedAsync(string email = "asha@contoso.example")
    {
        var user = TenantUser.CreateActive(Tenant, "Asha Verma", email, new[] { Role(UserRole.ManualReviewOperator) }, _hasher.Hash(OldPassword), Now);
        await _users.SaveAsync(user);
        return user;
    }

    private string TokenSentTo(string email) =>
        QueryHelpers.ParseQuery(new Uri(_outbox.LatestFor(email)!.AcceptUrl).Query)["token"].ToString();

    private async Task<IReadOnlyList<string>> ActionsAsync() =>
        (await _events.ListAsync(Tenant, null, 1, 100)).Items.Select(e => e.Action).ToArray();

    [Fact]
    public async Task Request_Emails_A_One_Hour_Reset_Link()
    {
        await SeedAsync();
        await _resets.RequestAsync(" ASHA@contoso.example ");

        var email = _outbox.LatestFor("asha@contoso.example")!;
        Assert.Equal("Reset your Bold IDP password", email.Subject);
        Assert.StartsWith("https://idp.example/reset-password?token=", email.AcceptUrl);
        Assert.Equal(Now.AddHours(1), email.ExpiresOn);
        Assert.Contains("We received a request to reset your Bold IDP password.", email.Body);
        Assert.Contains("Password Reset Requested", await ActionsAsync());
    }

    [Fact]
    public async Task Request_For_Unknown_Invited_Or_Disabled_Users_Sends_Nothing_And_Does_Not_Throw()
    {
        await _resets.RequestAsync("nobody@contoso.example");
        await _resets.RequestAsync("");

        var invited = TenantUser.CreateInvited(Tenant, "Ivy", "ivy@contoso.example", new[] { Role(UserRole.DocumentProcessor) }, Now);
        invited.IssueInvitation("h", Now);
        await _users.SaveAsync(invited);
        await _resets.RequestAsync("ivy@contoso.example");

        var disabled = await SeedAsync("dis@contoso.example");
        disabled.Disable(Now);
        await _users.SaveAsync(disabled);
        await _resets.RequestAsync("dis@contoso.example");

        Assert.Empty(_outbox.All);
    }

    [Fact]
    public async Task Repeated_Requests_Within_A_Minute_Send_One_Email()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        await _resets.RequestAsync("asha@contoso.example");
        Assert.Single(_outbox.All);

        _clock.Now = Now.AddMinutes(2);
        await _resets.RequestAsync("asha@contoso.example");
        Assert.Equal(2, _outbox.All.Count);
    }

    [Fact]
    public async Task Reset_Sets_The_New_Password_Signs_Out_Everywhere_And_Uses_Up_The_Link()
    {
        var user = await SeedAsync();
        var session = new AuthSession(Guid.NewGuid(), Tenant, user.Id, "s1", Now, Now.AddHours(8), false);
        await _sessions.SaveAsync(session);
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");

        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
        var response = await _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = NewPassword, ConfirmPassword = NewPassword });

        Assert.Equal("asha@contoso.example", response.Email);
        var stored = (await _users.GetAsync(Tenant, user.Id))!;
        Assert.True(_hasher.Verify(NewPassword, stored.PasswordHash!));
        Assert.False(_hasher.Verify(OldPassword, stored.PasswordHash!));
        Assert.True((await _sessions.FindByTokenHashAsync("s1"))!.Revoked);
        Assert.Equal("Invalid", (await _resets.InspectAsync(token)).Status);
        Assert.Contains("Password Reset Completed", await ActionsAsync());
    }

    [Fact]
    public async Task Expired_Link_Is_Reported_And_Rejected()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");
        _clock.Now = Now.AddMinutes(61);

        Assert.Equal("Expired", (await _resets.InspectAsync(token)).Status);
        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = NewPassword, ConfirmPassword = NewPassword }));
        Assert.Equal(new[] { new UserValidationError("token", UserMessages.PasswordResetInvalid) }, ex.Errors.ToArray());
    }

    [Fact]
    public async Task Weak_Or_Mismatched_Passwords_Return_Field_Errors_And_Keep_The_Link()
    {
        await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var token = TokenSentTo("asha@contoso.example");

        var ex = await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = token, Password = "short", ConfirmPassword = "other" }));
        Assert.Equal(new[] { "password", "confirmPassword" }, ex.Errors.Select(e => e.Field).ToArray());
        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
    }

    [Fact]
    public async Task Unknown_Token_Is_Invalid()
    {
        Assert.Equal("Invalid", (await _resets.InspectAsync("nope")).Status);
        Assert.Equal("Invalid", (await _resets.InspectAsync(" ")).Status);
        await Assert.ThrowsAsync<UserValidationException>(() =>
            _resets.ResetAsync(new ResetPasswordRequest { Token = "nope", Password = NewPassword, ConfirmPassword = NewPassword }));
    }

    [Fact]
    public async Task Admin_Reset_Emails_A_24_Hour_Link_Naming_The_Admin()
    {
        var user = await SeedAsync();
        var result = await _admin.SendPasswordResetAsync(user.Id, _adminActor);

        Assert.Equal("NotConfigured", result.Delivery);
        Assert.Equal(Now.AddHours(24), result.ExpiresOn);
        Assert.Contains("Asha Verma started a password reset for your Bold IDP account.", _outbox.LatestFor("asha@contoso.example")!.Body);
        Assert.Contains("Password Reset By Admin", await ActionsAsync());
        Assert.True(_hasher.Verify(OldPassword, (await _users.GetAsync(Tenant, user.Id))!.PasswordHash!));
    }

    [Fact]
    public async Task Admin_Copy_Reset_Link_Works_And_Replaces_Older_Links()
    {
        var user = await SeedAsync();
        await _resets.RequestAsync("asha@contoso.example");
        var older = TokenSentTo("asha@contoso.example");

        var link = await _admin.CreatePasswordResetLinkAsync(user.Id, _adminActor);
        var token = QueryHelpers.ParseQuery(new Uri(link.AcceptUrl).Query)["token"].ToString();

        Assert.StartsWith("https://idp.example/reset-password?token=", link.AcceptUrl);
        Assert.Equal("Invalid", (await _resets.InspectAsync(older)).Status);
        Assert.Equal("Valid", (await _resets.InspectAsync(token)).Status);
    }

    [Fact]
    public async Task Admin_Reset_For_An_Invited_User_Is_A_Conflict()
    {
        var invited = TenantUser.CreateInvited(Tenant, "Ivy", "ivy@contoso.example", new[] { Role(UserRole.DocumentProcessor) }, Now);
        invited.IssueInvitation("h", Now);
        await _users.SaveAsync(invited);
        var ex = await Assert.ThrowsAsync<UserConflictException>(() => _admin.SendPasswordResetAsync(invited.Id, _adminActor));
        Assert.Equal(UserMessages.ResetOnlyActive, ex.Message);
        await Assert.ThrowsAsync<UserNotFoundException>(() => _admin.CreatePasswordResetLinkAsync(Guid.NewGuid(), _adminActor));
    }
}
~~~~

---

### 9. CREATE `tests/BoldIdp.UnitTests/Identity/SmtpInvitationEmailSenderTests.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **177 lines**.

~~~~csharp
using System.Net;
using System.Net.Sockets;
using System.Text;
using BoldIdp.Application.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class SmtpInvitationEmailSenderTests
{
    /// <summary>A minimal SMTP server on localhost that records what it receives. No TLS.</summary>
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;

        public FakeSmtpServer(bool rejectAuth = false)
        {
            _listener.Start();
            _loop = Task.Run(() => AcceptAsync(rejectAuth));
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public List<string> RcptTo { get; } = new();
        public string? MailFrom { get; private set; }
        public string Data { get; private set; } = string.Empty;
        public string? AuthLine { get; private set; }

        private async Task AcceptAsync(bool rejectAuth)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 fake ESMTP");
                while (await reader.ReadLineAsync() is { } line)
                {
                    var upper = line.ToUpperInvariant();
                    if (upper.StartsWith("EHLO")) { await writer.WriteLineAsync("250-fake"); await writer.WriteLineAsync("250 AUTH LOGIN PLAIN"); }
                    else if (upper.StartsWith("AUTH"))
                    {
                        AuthLine = line;
                        if (rejectAuth) { await writer.WriteLineAsync("535 Authentication failed"); continue; }
                        if (upper.StartsWith("AUTH LOGIN") && line.Trim().Split(' ').Length == 2)
                        {
                            await writer.WriteLineAsync("334 VXNlcm5hbWU6"); await reader.ReadLineAsync();
                            await writer.WriteLineAsync("334 UGFzc3dvcmQ6"); await reader.ReadLineAsync();
                        }
                        else if (upper.StartsWith("AUTH LOGIN"))
                        {
                            await writer.WriteLineAsync("334 UGFzc3dvcmQ6"); await reader.ReadLineAsync();
                        }
                        await writer.WriteLineAsync("235 OK");
                    }
                    else if (upper.StartsWith("MAIL FROM")) { MailFrom = line; await writer.WriteLineAsync(rejectAuth ? "530 Authentication required" : "250 OK"); }
                    else if (upper.StartsWith("RCPT TO")) { RcptTo.Add(line); await writer.WriteLineAsync("250 OK"); }
                    else if (upper == "DATA")
                    {
                        await writer.WriteLineAsync("354 End with .");
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync() is { } d && d != ".") data.AppendLine(d);
                        Data = data.ToString();
                        await writer.WriteLineAsync("250 Queued");
                    }
                    else if (upper == "QUIT") { await writer.WriteLineAsync("221 Bye"); break; }
                    else await writer.WriteLineAsync("250 OK");
                }
            }
            catch (Exception) when (true)
            {
                // Test server: connection errors end the session.
            }
        }

        public Task Done => _loop;

        public void Dispose() => _listener.Stop();
    }

    private static SmtpInvitationEmailSender Sender(EmailSettings settings, InMemoryInvitationOutbox? outbox = null) =>
        new(outbox ?? new InMemoryInvitationOutbox(), new StaticOptions(settings), NullLogger<SmtpInvitationEmailSender>.Instance);

    private sealed class StaticOptions(EmailSettings value) : IOptionsMonitor<EmailSettings>
    {
        public EmailSettings CurrentValue => value;
        public EmailSettings Get(string? name) => value;
        public IDisposable? OnChange(Action<EmailSettings, string?> listener) => null;
    }

    private static InvitationEmail Email() =>
        InvitationEmailComposer.Compose("marco@contoso.example", "Marco Ortiz", "Asha Verma", "https://idp.example/accept-invitation?token=abc", Now.AddDays(14));

    [Fact]
    public async Task Not_Configured_Logs_Only_And_Keeps_The_Outbox()
    {
        var outbox = new InMemoryInvitationOutbox();
        var result = await Sender(new EmailSettings(), outbox).SendAsync(Email());
        Assert.Equal(InvitationDelivery.NotConfigured, result);
        Assert.NotNull(outbox.LatestFor("marco@contoso.example"));
    }

    [Fact]
    public void Configured_Needs_Host_And_From_Address()
    {
        Assert.False(new EmailSettings { Host = "smtp.example" }.IsConfigured);
        Assert.False(new EmailSettings { FromAddress = "noreply@example" }.IsConfigured);
        Assert.True(new EmailSettings { Host = "smtp.example", FromAddress = "noreply@example" }.IsConfigured);
    }

    [Fact]
    public async Task Sends_To_The_Smtp_Server_With_Text_And_Html()
    {
        using var server = new FakeSmtpServer();
        var outbox = new InMemoryInvitationOutbox();
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, FromAddress = "noreply@bold-idp.example", FromName = "Bold IDP" }, outbox)
            .SendAsync(Email());
        await server.Done.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(InvitationDelivery.Sent, result);
        Assert.Contains("noreply@bold-idp.example", server.MailFrom);
        Assert.Contains("marco@contoso.example", Assert.Single(server.RcptTo));
        Assert.Contains("Subject: You're invited to Bold IDP", server.Data);
        Assert.Contains("text/plain", server.Data);
        Assert.Contains("text/html", server.Data);
        Assert.Null(server.AuthLine);
        Assert.NotNull(outbox.LatestFor("marco@contoso.example"));
    }

    [Fact]
    public async Task Logs_In_When_A_Username_Is_Set()
    {
        using var server = new FakeSmtpServer();
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, FromAddress = "noreply@bold-idp.example", Username = "mailer", Password = "secret" })
            .SendAsync(Email());
        await server.Done.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(InvitationDelivery.Sent, result);
        Assert.NotNull(server.AuthLine);
    }

    [Fact]
    public async Task Rejected_Login_Is_Reported_As_Failed_Not_Thrown()
    {
        using var server = new FakeSmtpServer(rejectAuth: true);
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, FromAddress = "noreply@bold-idp.example", Username = "mailer", Password = "wrong" })
            .SendAsync(Email());
        Assert.Equal(InvitationDelivery.Failed, result);
    }

    [Fact]
    public async Task Unreachable_Server_Is_Reported_As_Failed_Not_Thrown()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, FromAddress = "noreply@bold-idp.example", TimeoutSeconds = 5 })
            .SendAsync(Email());
        Assert.Equal(InvitationDelivery.Failed, result);
    }

    [Fact]
    public void Html_Body_Has_The_Link_And_Escapes_Names()
    {
        var email = InvitationEmailComposer.Compose("x@example", "<script>", "Asha & Co", "https://idp.example/accept-invitation?token=a&b", Now.AddDays(14));
        Assert.Contains("&lt;script&gt;", email.HtmlBody);
        Assert.Contains("Asha &amp; Co", email.HtmlBody);
        Assert.Contains("https://idp.example/accept-invitation?token=a&amp;b", email.HtmlBody);
        Assert.Contains("Set your password", email.HtmlBody);
    }
}
~~~~

---

When every file above is done, continue with Part 8.
