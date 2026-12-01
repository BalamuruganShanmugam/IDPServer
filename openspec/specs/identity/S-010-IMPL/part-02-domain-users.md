# S-010-IMPL Server (bold-idp-server) — Part 2 of 8: Domain users

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 2 creates the user model: roles, statuses, validation rules, messages, invitation and password reset rules.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Domain/Identity/UserRole.cs` | CREATE | 60 |
| 2 | `src/BoldIdp.Domain/Identity/RoleAssignment.cs` | CREATE | 37 |
| 3 | `src/BoldIdp.Domain/Identity/UserStatus.cs` | CREATE | 31 |
| 4 | `src/BoldIdp.Domain/Identity/UserMessages.cs` | CREATE | 29 |
| 5 | `src/BoldIdp.Domain/Identity/UserErrors.cs` | CREATE | 23 |
| 6 | `src/BoldIdp.Domain/Identity/UserRules.cs` | CREATE | 79 |
| 7 | `src/BoldIdp.Domain/Identity/TenantUser.cs` | CREATE | 263 |

---

### 1. CREATE `src/BoldIdp.Domain/Identity/UserRole.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **60 lines**.

~~~~csharp
namespace BoldIdp.Domain.Identity;

/// <summary>The five predefined roles. The enum order IS the display order (master spec §3). Do not reorder.</summary>
public enum UserRole
{
    TenantAdmin = 0,
    SchemaDesigner = 1,
    DocumentProcessor = 2,
    ManualReviewOperator = 3,
    ProcessingSupervisor = 4
}

public static class UserRoles
{
    public static IReadOnlyList<UserRole> DisplayOrder { get; } = new[]
    {
        UserRole.TenantAdmin, UserRole.SchemaDesigner, UserRole.DocumentProcessor, UserRole.ManualReviewOperator, UserRole.ProcessingSupervisor
    };

    public static string Label(UserRole role) => role switch
    {
        UserRole.TenantAdmin => "Tenant Administrator",
        UserRole.SchemaDesigner => "Schema Designer",
        UserRole.DocumentProcessor => "Document Processor",
        UserRole.ManualReviewOperator => "Manual Review Operator",
        UserRole.ProcessingSupervisor => "Processing Supervisor",
        _ => role.ToString()
    };

    /// <summary>Schema-scoped roles can be limited to selected schemas. TenantAdmin and SchemaDesigner always cover all schemas.</summary>
    public static bool IsSchemaScoped(UserRole role) =>
        role is UserRole.DocumentProcessor or UserRole.ManualReviewOperator or UserRole.ProcessingSupervisor;

    /// <summary>Lower number = higher priority. Used to pick the primary role.</summary>
    public static int Priority(UserRole role) => role switch
    {
        UserRole.TenantAdmin => 1,
        UserRole.ProcessingSupervisor => 2,
        UserRole.SchemaDesigner => 3,
        UserRole.ManualReviewOperator => 4,
        UserRole.DocumentProcessor => 5,
        _ => 99
    };

    /// <summary>Exact, case-sensitive match on the key ("TenantAdmin"). Numbers and other spellings are rejected.</summary>
    public static bool TryParse(string? value, out UserRole role)
    {
        foreach (var candidate in DisplayOrder)
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }
}
~~~~

---

### 2. CREATE `src/BoldIdp.Domain/Identity/RoleAssignment.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **37 lines**.

~~~~csharp
namespace BoldIdp.Domain.Identity;

/// <summary>One role given to one user, with its schema scope (master spec §6.1).</summary>
public sealed record RoleAssignment(UserRole Role, bool AllSchemas, IReadOnlyList<string> SchemaIds)
{
    /// <summary>
    /// Non-scoped roles always become AllSchemas = true with no ids.
    /// Scoped roles with AllSchemas = true keep no ids.
    /// Scoped roles with AllSchemas = false keep distinct, trimmed, non-empty ids in the given order.
    /// </summary>
    public RoleAssignment Normalize()
    {
        if (!UserRoles.IsSchemaScoped(Role) || AllSchemas)
        {
            return new RoleAssignment(Role, true, Array.Empty<string>());
        }

        var ids = (SchemaIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new RoleAssignment(Role, false, ids);
    }

    /// <summary>Keeps the first assignment per role, normalizes each, and sorts by display order.</summary>
    public static IReadOnlyList<RoleAssignment> NormalizeAll(IEnumerable<RoleAssignment> roles) =>
        (roles ?? Array.Empty<RoleAssignment>())
            .GroupBy(r => r.Role)
            .Select(g => g.First().Normalize())
            .OrderBy(r => (int)r.Role)
            .ToArray();

    /// <summary>True when both have the same flag and the same ids in the same order.</summary>
    public bool SameScopeAs(RoleAssignment other) =>
        AllSchemas == other.AllSchemas && SchemaIds.SequenceEqual(other.SchemaIds, StringComparer.Ordinal);
}
~~~~

---

### 3. CREATE `src/BoldIdp.Domain/Identity/UserStatus.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **31 lines**.

~~~~csharp
namespace BoldIdp.Domain.Identity;

/// <summary>Stored status. "Expired" is never stored; see <see cref="UserDisplayStatus"/>.</summary>
public enum UserStatus
{
    Invited = 0,
    Accepted = 1,
    Active = 2,
    Disabled = 3
}

/// <summary>Status strings returned by the API (master spec §6.2).</summary>
public static class UserDisplayStatus
{
    public const string Invited = "Invited";
    public const string Expired = "Expired";
    public const string Accepted = "Accepted";
    public const string Active = "Active";
    public const string Disabled = "Disabled";
}

/// <summary>Row actions returned as allowedActions (master spec §6.4).</summary>
public static class UserActions
{
    public const string Edit = "Edit";
    public const string Delete = "Delete";
    public const string Disable = "Disable";
    public const string Enable = "Enable";
    public const string ResendInvite = "ResendInvite";
    public const string ResetPassword = "ResetPassword";
}
~~~~

---

### 4. CREATE `src/BoldIdp.Domain/Identity/UserMessages.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **29 lines**.

~~~~csharp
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
    public const string InvitationInvalid = "This invitation link is invalid or has expired. Ask your administrator to resend it."; // M17
    public const string PasswordPolicy = "Password must be at least 8 characters and contain a letter and a number."; // M18
    public const string PasswordsDoNotMatch = "Passwords do not match.";                                 // M19

    public static string SelectSchemaOrAllowAll(string roleLabel) =>                                     // M07
        $"Select at least one schema or turn on Allow All Current and Future Skills for {roleLabel}";

    public static string UnknownRole(string? value) => $"Unknown role: {value}";                         // M15
}
~~~~

---

### 5. CREATE `src/BoldIdp.Domain/Identity/UserErrors.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **23 lines**.

~~~~csharp
namespace BoldIdp.Domain.Identity;

public sealed record UserValidationError(string Field, string Message);

/// <summary>Input is invalid. Maps to HTTP 400 with errors[{field,message}].</summary>
public sealed class UserValidationException : Exception
{
    public UserValidationException(IReadOnlyList<UserValidationError> errors)
        : base(errors.Count > 0 ? errors[0].Message : "The request is invalid.")
    {
        Errors = errors;
    }

    public IReadOnlyList<UserValidationError> Errors { get; }
}

/// <summary>A rule blocks the operation (last admin, own account, wrong status). Maps to HTTP 409.</summary>
public sealed class UserConflictException : Exception
{
    public UserConflictException(string message) : base(message)
    {
    }
}
~~~~

---

### 6. CREATE `src/BoldIdp.Domain/Identity/UserRules.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **79 lines**.

~~~~csharp
using System.Text.RegularExpressions;

namespace BoldIdp.Domain.Identity;

public static class UserRules
{
    public const int MaxNameLength = 100;
    public const int MaxEmailLength = 254;
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(14);

    /// <summary>A reset link the user asks for ("Forgot password?") works for one hour.</summary>
    public static readonly TimeSpan SelfServicePasswordResetLifetime = TimeSpan.FromHours(1);

    /// <summary>A reset link an administrator sends or copies works for 24 hours (it may be passed on by chat or phone).</summary>
    public static readonly TimeSpan AdminPasswordResetLifetime = TimeSpan.FromHours(24);

    /// <summary>"Forgot password?" sends at most one email per user in this period; extra requests are ignored silently.</summary>
    public static readonly TimeSpan PasswordResetRequestCooldown = TimeSpan.FromMinutes(1);

    private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>R1, R2, R3. Empty name or email returns ONLY the single "general" error.</summary>
    public static IReadOnlyList<UserValidationError> ValidateProfile(string? name, string? email)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email))
        {
            return new[] { new UserValidationError("general", UserMessages.NameAndEmailRequired) };
        }

        var errors = new List<UserValidationError>();
        if (name.Trim().Length > MaxNameLength)
        {
            errors.Add(new UserValidationError("name", UserMessages.NameTooLong));
        }

        var trimmedEmail = email.Trim();
        if (trimmedEmail.Length > MaxEmailLength || !EmailPattern.IsMatch(trimmedEmail))
        {
            errors.Add(new UserValidationError("email", UserMessages.InvalidEmail));
        }

        return errors;
    }

    /// <summary>R5 (count) and R6. Pass roles that went through <see cref="RoleAssignment.NormalizeAll"/>.</summary>
    public static IReadOnlyList<UserValidationError> ValidateRoles(IReadOnlyList<RoleAssignment> normalizedRoles)
    {
        if (normalizedRoles.Count == 0)
        {
            return new[] { new UserValidationError("roles", UserMessages.PickAtLeastOneRole) };
        }

        return normalizedRoles
            .Where(r => UserRoles.IsSchemaScoped(r.Role) && !r.AllSchemas && r.SchemaIds.Count == 0)
            .Select(r => new UserValidationError("roles", UserMessages.SelectSchemaOrAllowAll(UserRoles.Label(r.Role))))
            .ToArray();
    }

    /// <summary>D-28: at least 8 characters, at least one letter and one digit.</summary>
    public static bool IsValidPassword(string? password) =>
        password is { Length: >= 8 } && password.Any(char.IsLetter) && password.Any(char.IsDigit);

    /// <summary>
    /// R8. True when the target is currently an active Tenant Administrator, will no longer be one after the change,
    /// and no other user of the tenant is an active Tenant Administrator.
    /// </summary>
    public static bool WouldRemoveLastActiveTenantAdmin(IEnumerable<TenantUser> tenantUsers, TenantUser target, bool targetIsActiveTenantAdminAfter)
    {
        if (!target.IsActiveTenantAdmin || targetIsActiveTenantAdminAfter)
        {
            return false;
        }

        return !tenantUsers.Any(u => u.Id != target.Id && u.IsActiveTenantAdmin);
    }
}
~~~~

---

### 7. CREATE `src/BoldIdp.Domain/Identity/TenantUser.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **263 lines**.

~~~~csharp
namespace BoldIdp.Domain.Identity;

public sealed record ProfileChange(bool NameChanged, bool EmailChanged);

/// <summary>A user of one tenant (master spec §6). Mutations are serialized by the application's UserMutationGate.</summary>
public sealed class TenantUser
{
    private TenantUser(Guid id, Guid tenantId, DateTimeOffset now)
    {
        Id = id;
        TenantId = tenantId;
        CreatedOn = now;
        UpdatedOn = now;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string NormalizedEmail { get; private set; } = string.Empty;
    public UserStatus Status { get; private set; }
    public IReadOnlyList<RoleAssignment> Roles { get; private set; } = Array.Empty<RoleAssignment>();
    public string? PasswordHash { get; private set; }
    public string? InvitationTokenHash { get; private set; }
    public DateTimeOffset? InvitationExpiresOn { get; private set; }
    public DateTimeOffset? InvitedOn { get; private set; }
    /// <summary>SHA-256 hex of the current password reset token, or null. Only the newest link works.</summary>
    public string? PasswordResetTokenHash { get; private set; }
    public DateTimeOffset? PasswordResetExpiresOn { get; private set; }
    public DateTimeOffset? PasswordResetIssuedOn { get; private set; }
    public DateTimeOffset? AcceptedOn { get; private set; }
    public DateTimeOffset? LastLoginOn { get; private set; }
    public DateTimeOffset CreatedOn { get; }
    public DateTimeOffset UpdatedOn { get; private set; }
    public bool IsDeleted { get; private set; }
    public DateTimeOffset? DeletedOn { get; private set; }

    public bool IsActiveTenantAdmin => !IsDeleted && Status == UserStatus.Active && HasRole(UserRole.TenantAdmin);

    public bool CanSignIn => !IsDeleted && (Status == UserStatus.Accepted || Status == UserStatus.Active) && PasswordHash is not null;

    public bool HasRole(UserRole role) => Roles.Any(r => r.Role == role);

    /// <summary>New user in status Invited. The caller must call <see cref="IssueInvitation"/> before saving.</summary>
    public static TenantUser CreateInvited(Guid tenantId, string name, string email, IEnumerable<RoleAssignment> roles, DateTimeOffset now)
    {
        var normalized = RoleAssignment.NormalizeAll(roles);
        var errors = UserRules.ValidateProfile(name, email).Concat(UserRules.ValidateRoles(normalized)).ToList();
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        var user = new TenantUser(Guid.NewGuid(), tenantId, now) { Status = UserStatus.Invited };
        user.SetProfile(name, email);
        user.Roles = normalized;
        return user;
    }

    /// <summary>Bootstrap administrator only: created Active with a password, no invitation.</summary>
    public static TenantUser CreateActive(Guid tenantId, string name, string email, IEnumerable<RoleAssignment> roles, string passwordHash, DateTimeOffset now)
    {
        var normalized = RoleAssignment.NormalizeAll(roles);
        var errors = UserRules.ValidateProfile(name, email).Concat(UserRules.ValidateRoles(normalized)).ToList();
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        var user = new TenantUser(Guid.NewGuid(), tenantId, now) { Status = UserStatus.Active, PasswordHash = passwordHash, AcceptedOn = now };
        user.SetProfile(name, email);
        user.Roles = normalized;
        return user;
    }

    public string DisplayStatus(DateTimeOffset now) => Status switch
    {
        UserStatus.Invited when InvitationExpiresOn is { } expires && now > expires => UserDisplayStatus.Expired,
        UserStatus.Invited => UserDisplayStatus.Invited,
        UserStatus.Accepted => UserDisplayStatus.Accepted,
        UserStatus.Active => UserDisplayStatus.Active,
        _ => UserDisplayStatus.Disabled
    };

    /// <summary>Invited or Expired.</summary>
    public bool IsAwaitingAcceptance(DateTimeOffset now) => Status == UserStatus.Invited;

    /// <summary>R12, R16. Stores a new token hash and a new 14-day expiry. Older tokens stop working.</summary>
    public void IssueInvitation(string tokenHash, DateTimeOffset now)
    {
        if (IsDeleted || Status != UserStatus.Invited)
        {
            throw new UserConflictException(UserMessages.ResendOnlyInvited);
        }

        InvitationTokenHash = tokenHash;
        InvitedOn = now;
        InvitationExpiresOn = now + UserRules.InvitationLifetime;
        UpdatedOn = now;
    }

    /// <summary>R1–R3, R11. Validates, then applies. Returns which fields changed (email compared normalized).</summary>
    public ProfileChange UpdateProfile(string name, string email, DateTimeOffset now)
    {
        var errors = UserRules.ValidateProfile(name, email);
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        var nameChanged = !string.Equals(Name, name.Trim(), StringComparison.Ordinal);
        var emailChanged = !string.Equals(NormalizedEmail, UserRules.NormalizeEmail(email), StringComparison.Ordinal);
        if (emailChanged && !IsAwaitingAcceptance(now))
        {
            throw new UserValidationException(new[] { new UserValidationError("email", UserMessages.EmailLockedAfterAcceptance) });
        }

        if (nameChanged || !string.Equals(Email, email.Trim(), StringComparison.Ordinal))
        {
            SetProfile(name, email);
            UpdatedOn = now;
        }

        return new ProfileChange(nameChanged, emailChanged);
    }

    /// <summary>R5, R6. Replaces all role assignments. Returns the normalized list now stored.</summary>
    public IReadOnlyList<RoleAssignment> ReplaceRoles(IEnumerable<RoleAssignment> roles, DateTimeOffset now)
    {
        var normalized = RoleAssignment.NormalizeAll(roles);
        var errors = UserRules.ValidateRoles(normalized);
        if (errors.Count > 0)
        {
            throw new UserValidationException(errors);
        }

        Roles = normalized;
        UpdatedOn = now;
        return normalized;
    }

    /// <summary>R17. Requires stored Invited, not deleted, not expired.</summary>
    public void AcceptInvitation(string passwordHash, DateTimeOffset now)
    {
        if (IsDeleted || Status != UserStatus.Invited || InvitationExpiresOn is null || now > InvitationExpiresOn.Value)
        {
            throw new UserConflictException(UserMessages.InvitationInvalid);
        }

        PasswordHash = passwordHash;
        Status = UserStatus.Accepted;
        AcceptedOn = now;
        InvitationTokenHash = null;
        UpdatedOn = now;
    }

    /// <summary>True for a user who has set a password and may sign in (Accepted or Active, not disabled or deleted).</summary>
    public bool CanResetPassword => !IsDeleted && (Status == UserStatus.Accepted || Status == UserStatus.Active) && PasswordHash is not null;

    /// <summary>Stores a new reset token hash valid for <paramref name="lifetime"/>. Older reset links stop working.</summary>
    public void IssuePasswordReset(string tokenHash, DateTimeOffset now, TimeSpan lifetime)
    {
        if (!CanResetPassword)
        {
            throw new UserConflictException(UserMessages.ResetOnlyActive);
        }

        PasswordResetTokenHash = tokenHash;
        PasswordResetIssuedOn = now;
        PasswordResetExpiresOn = now + lifetime;
        UpdatedOn = now;
    }

    /// <summary>True while a "Forgot password?" email was sent within the cooldown period.</summary>
    public bool PasswordResetRecentlyIssued(DateTimeOffset now) =>
        PasswordResetIssuedOn is { } issued && now - issued < UserRules.PasswordResetRequestCooldown;

    /// <summary>True when the stored reset link exists and has not expired.</summary>
    public bool HasValidPasswordReset(DateTimeOffset now) =>
        CanResetPassword && PasswordResetTokenHash is not null && PasswordResetExpiresOn is { } expires && now <= expires;

    /// <summary>Sets the new password and uses up the reset link.</summary>
    public void ResetPassword(string passwordHash, DateTimeOffset now)
    {
        if (!HasValidPasswordReset(now))
        {
            throw new UserConflictException(UserMessages.PasswordResetInvalid);
        }

        PasswordHash = passwordHash;
        PasswordResetTokenHash = null;
        PasswordResetExpiresOn = null;
        UpdatedOn = now;
    }

    /// <summary>R18. Accepted becomes Active on the first successful sign-in.</summary>
    public void RecordSuccessfulLogin(DateTimeOffset now)
    {
        if (Status == UserStatus.Accepted)
        {
            Status = UserStatus.Active;
        }

        LastLoginOn = now;
        UpdatedOn = now;
    }

    /// <summary>R13. Allowed from Active or Accepted.</summary>
    public void Disable(DateTimeOffset now)
    {
        if (Status != UserStatus.Active && Status != UserStatus.Accepted)
        {
            throw new UserConflictException(UserMessages.DisableOnlyActive);
        }

        Status = UserStatus.Disabled;
        PasswordResetTokenHash = null;
        PasswordResetExpiresOn = null;
        UpdatedOn = now;
    }

    /// <summary>R13. Allowed from Disabled only. Always returns to Active.</summary>
    public void Enable(DateTimeOffset now)
    {
        if (Status != UserStatus.Disabled)
        {
            throw new UserConflictException(UserMessages.EnableOnlyDisabled);
        }

        Status = UserStatus.Active;
        UpdatedOn = now;
    }

    /// <summary>R15. Soft delete.</summary>
    public void MarkDeleted(DateTimeOffset now)
    {
        IsDeleted = true;
        DeletedOn = now;
        InvitationTokenHash = null;
        PasswordResetTokenHash = null;
        UpdatedOn = now;
    }

    /// <summary>Master spec §6.4. The caller's own row loses Disable and Delete.</summary>
    public IReadOnlyList<string> AllowedActions(DateTimeOffset now, bool isSelf)
    {
        IReadOnlyList<string> actions = DisplayStatus(now) switch
        {
            UserDisplayStatus.Invited or UserDisplayStatus.Expired => new[] { UserActions.Edit, UserActions.ResendInvite, UserActions.Delete },
            UserDisplayStatus.Accepted or UserDisplayStatus.Active => new[] { UserActions.Edit, UserActions.ResetPassword, UserActions.Disable, UserActions.Delete },
            _ => new[] { UserActions.Edit, UserActions.Enable, UserActions.Delete }
        };

        return isSelf ? actions.Where(a => a != UserActions.Disable && a != UserActions.Delete).ToArray() : actions;
    }

    private void SetProfile(string name, string email)
    {
        Name = name.Trim();
        Email = email.Trim();
        NormalizedEmail = UserRules.NormalizeEmail(email);
    }
}
~~~~

---

When every file above is done, continue with Part 3.
