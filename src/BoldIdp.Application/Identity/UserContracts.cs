using BoldIdp.Domain.Identity;

namespace BoldIdp.Application.Identity;

/// <summary>JSON: { "role": "ProcessingSupervisor", "allSchemas": false, "schemaIds": ["pkg_invoice"] }</summary>
public sealed record RoleAssignmentDto(string Role, bool AllSchemas, IReadOnlyList<string>? SchemaIds)
{
    public static RoleAssignmentDto From(RoleAssignment r) => new(r.Role.ToString(), r.AllSchemas, r.SchemaIds.ToArray());
}

public sealed record CreateUserRequest
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public IReadOnlyList<RoleAssignmentDto>? Roles { get; init; }
}

public sealed record UpdateUserRequest
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public IReadOnlyList<RoleAssignmentDto>? Roles { get; init; }

    /// <summary>"Active" or "Disabled". Applied only when the user is Active or Disabled (R14). Any other value is ignored.</summary>
    public string? Status { get; init; }
}

public sealed record UserDto(
    Guid Id,
    string Name,
    string Email,
    string Status,
    IReadOnlyList<RoleAssignmentDto> Roles,
    DateTimeOffset? InvitationExpiresOn,
    DateTimeOffset CreatedOn,
    DateTimeOffset? LastLoginOn,
    IReadOnlyList<string> AllowedActions)
{
    public static UserDto From(TenantUser user, DateTimeOffset now, Guid? callerId) => new(
        user.Id,
        user.Name,
        user.Email,
        user.DisplayStatus(now),
        user.Roles.Select(RoleAssignmentDto.From).ToArray(),
        user.Status == UserStatus.Invited ? user.InvitationExpiresOn : null,
        user.CreatedOn,
        user.LastLoginOn,
        user.AllowedActions(now, callerId is { } id && id == user.Id));

    /// <summary>
    /// Set only on the response of a call that sent an invitation (invite, resend, email change):
    /// "Sent", "NotConfigured" or "Failed". Null otherwise.
    /// </summary>
    public string? InvitationDelivery { get; init; }
}

public sealed class UserNotFoundException : Exception
{
    public UserNotFoundException() : base(UserMessages.UserNotFound)
    {
    }
}

/// <summary>Result of "Copy invite link": the accept URL (contains a fresh token) and when it expires.</summary>
public sealed record InvitationLinkDto(string AcceptUrl, DateTimeOffset ExpiresOn);

/// <summary>Result of the admin "Reset password" action. Delivery: "Sent", "NotConfigured" or "Failed".</summary>
public sealed record PasswordResetSentDto(string Delivery, DateTimeOffset ExpiresOn);
