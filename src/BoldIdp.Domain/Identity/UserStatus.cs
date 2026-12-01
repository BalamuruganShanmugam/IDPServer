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
