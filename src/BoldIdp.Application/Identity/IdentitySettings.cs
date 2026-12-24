namespace BoldIdp.Application.Identity;

/// <summary>Configuration section "Identity" (master spec §11).</summary>
public sealed class IdentitySettings
{
    public const string SectionName = "Identity";
    public const string DefaultInvitationBaseUrl = "http://localhost:5173";

    /// <summary>Development only: ignored in every other environment, so it cannot be switched on in production.</summary>
    public bool AllowPlaceholderAuthentication { get; set; }

    /// <summary>Set from App:PublicUrl by <see cref="PublicUrlDefaults"/>.</summary>
    public string InvitationBaseUrl { get; set; } = string.Empty;

    public BootstrapAdminSettings BootstrapAdmin { get; set; } = new();

    /// <summary>The base URL without a trailing slash; the default when empty.</summary>
    public string EffectiveInvitationBaseUrl =>
        string.IsNullOrWhiteSpace(InvitationBaseUrl) ? DefaultInvitationBaseUrl : InvitationBaseUrl.Trim().TrimEnd('/');
}

public sealed class BootstrapAdminSettings
{
    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Password);
}
