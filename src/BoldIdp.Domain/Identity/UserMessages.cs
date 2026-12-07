namespace BoldIdp.Domain.Identity;

public static class UserMessages
{
    public const string NameAndEmailRequired = "Enter name and email on General tab";                  // M01
    public const string EmailAlreadyExists = "Email already exists in this tenant";                     // M02
    public const string PickAtLeastOneRole = "Pick at least one role";                                  // M03
    public const string LastActiveTenantAdmin = "Cannot disable, delete, or modify the last active Tenant Administrator."; // M04
    public const string InvalidEmail = "Enter a valid email address";                                    // M05
    public const string NameTooLong = "Name must be 100 characters or fewer";                            // M06
    public const string CannotChangeOwnAccess = "You cannot disable or delete your own account.";        // M08
    public const string EmailLockedAfterAcceptance = "Email can only be changed before the invitation is accepted."; // M09
    public const string ResendOnlyInvited = "Invitations can only be resent to invited users.";          // M10
    public const string DisableOnlyActive = "Only active users can be disabled.";                        // M11
    public const string ResetOnlyActive = "Passwords can only be reset for users who have set a password. Resend the invitation instead.";
    public const string PasswordResetInvalid = "This password reset link is invalid or has expired. Request a new one from the sign-in page.";
    public const string EnableOnlyDisabled = "Only disabled users can be enabled.";                      // M12
    public const string UserNotFound = "User not found.";                                                // M13
    public const string UnknownSchemas = "One or more selected schemas no longer exist.";                // M14
    public const string LoginFailed = "Email or password is incorrect.";                                 // M16
    public const string AccountDisabled = "Your account has been disabled. Please contact your administrator."; // D-02: only after a correct password
    public const string InvitationInvalid = "This invitation link is invalid or has expired. Ask your administrator to resend it."; // M17
    public const string PasswordPolicy = "Password must be at least 8 characters and contain a letter and a number."; // M18
    public const string PasswordsDoNotMatch = "Passwords do not match.";                                 // M19

    public static string SelectSchemaOrAllowAll(string roleLabel) =>                                     // M07
        $"Select at least one schema or turn on Allow All Current and Future Skills for {roleLabel}";

    public static string UnknownRole(string? value) => $"Unknown role: {value}";                         // M15
}
