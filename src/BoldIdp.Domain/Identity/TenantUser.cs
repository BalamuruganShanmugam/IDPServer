namespace BoldIdp.Domain.Identity;

public sealed record ProfileChange(bool NameChanged, bool EmailChanged);

/// <summary>A user of one tenant (master spec §6). Mutations are serialized by the application's UserMutationGate.</summary>
public sealed class TenantUser
{
    /// <summary>For the database mapping (EF Core) only.</summary>
    private TenantUser()
    {
    }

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
