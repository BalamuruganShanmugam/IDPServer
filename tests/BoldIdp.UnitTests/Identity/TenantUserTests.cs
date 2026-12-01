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
