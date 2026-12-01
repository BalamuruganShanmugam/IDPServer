using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

public sealed record LoginRequest
{
    public string Email { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
}

public sealed record TenantDto(string TenantId, string TenantName)
{
    public const string DefaultTenantName = "Default tenant";
}

/// <summary>Master spec §10.5 SessionUser. Ids are strings to match the client type.</summary>
public sealed record SessionUserDto(
    string UserId,
    string UserName,
    string Email,
    string Role,
    IReadOnlyList<string> Roles,
    IReadOnlyList<RoleAssignmentDto> RoleAssignments,
    IReadOnlyList<string> Permissions,
    string TenantId,
    string TenantName)
{
    public static SessionUserDto From(TenantUser user)
    {
        var roles = user.Roles.Select(r => r.Role).ToArray();
        var primary = roles.OrderBy(UserRoles.Priority).First();
        return new SessionUserDto(
            user.Id.ToString(),
            user.Name,
            user.Email,
            primary.ToString(),
            roles.Select(r => r.ToString()).ToArray(),
            user.Roles.Select(RoleAssignmentDto.From).ToArray(),
            RolePermissionMap.PermissionsFor(roles),
            user.TenantId.ToString(),
            TenantDto.DefaultTenantName);
    }
}

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresOn, SessionUserDto User, TenantDto Tenant);

public sealed record SessionResponse(SessionUserDto User, TenantDto Tenant);

public sealed record InspectInvitationRequest
{
    public string Token { get; init; } = string.Empty;
}

/// <summary>Status: "Valid", "Expired" or "Invalid". Name, Email and ExpiresOn are null when Invalid.</summary>
public sealed record InvitationInfoDto(string Status, string? Name, string? Email, DateTimeOffset? ExpiresOn);

public sealed record AcceptInvitationRequest
{
    public string Token { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string ConfirmPassword { get; init; } = string.Empty;
}

public sealed record AcceptInvitationResponse(string Email);

/// <summary>Any login failure (R18, D-20). Always carries M16.</summary>
public sealed class LoginFailedException : Exception
{
    public LoginFailedException() : base(UserMessages.LoginFailed)
    {
    }
}

public sealed record ForgotPasswordRequest
{
    public string Email { get; init; } = string.Empty;
}

public sealed record InspectPasswordResetRequest
{
    public string Token { get; init; } = string.Empty;
}

/// <summary>Status: "Valid", "Expired" or "Invalid". Email and ExpiresOn are null when Invalid.</summary>
public sealed record PasswordResetInfoDto(string Status, string? Email, DateTimeOffset? ExpiresOn)
{
    public static PasswordResetInfoDto Invalid { get; } = new("Invalid", null, null);
}

public sealed record ResetPasswordRequest
{
    public string Token { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public string ConfirmPassword { get; init; } = string.Empty;
}

public sealed record ResetPasswordResponse(string Email);
