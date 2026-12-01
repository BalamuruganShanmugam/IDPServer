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
