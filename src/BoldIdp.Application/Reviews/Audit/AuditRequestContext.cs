namespace BoldIdp.Application.Reviews.Audit;

/// <summary>Request-scoped caller details recorded in the audit entry (S-004R §8.1 actor name/role and context.ipAddress).</summary>
public interface IAuditRequestContext
{
    Guid? UserId { get; }

    string? UserName { get; }

    string? Role { get; }

    string? IpAddress { get; }
}
