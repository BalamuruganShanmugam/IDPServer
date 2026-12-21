using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Identity;

public static class AdminAuditCategories
{
    public const string User = "User";
    public const string Security = "Security";
    public const string Schema = "Schema";
    public const string Permission = "Permission";
    public const string Document = "Document";

    public static IReadOnlyList<string> All { get; } = new[] { User, Security, Schema, Permission, Document };
}

/// <summary>Action texts (master spec §9.2). Copy exactly.</summary>
public static class AdminAuditActions
{
    public const string UserCreated = "User Created";
    public const string UserInvited = "User Invited";
    public const string InvitationResent = "Invitation Resent";
    public const string UserUpdated = "User Updated";
    public const string UserEnabled = "User Enabled";
    public const string UserDisabled = "User Disabled";
    public const string UserDeleted = "User Deleted";
    public const string RoleAssigned = "Role Assigned";
    public const string RoleRemoved = "Role Removed";
    public const string SchemaAssigned = "Schema Assigned";
    public const string SchemaRemoved = "Schema Removed";
    public const string AllowAllEnabled = "Allow All Current and Future Skills Enabled";
    public const string AllowAllDisabled = "Allow All Current and Future Skills Disabled";
    public const string LoginSuccess = "Login Success";
    public const string LoginFailure = "Login Failure";
    public const string PasswordResetRequested = "Password Reset Requested";
    public const string PasswordResetByAdmin = "Password Reset By Admin";
    public const string PasswordResetCompleted = "Password Reset Completed";
    public const string SchemaCreated = "Schema Created";
    public const string SchemaUpdated = "Schema Updated";
    public const string SchemaDeleted = "Schema Deleted";
    public const string SchemaCloned = "Schema Cloned";
    public const string SchemaPublished = "Schema Published";
    public const string AiSettingsUpdated = "AI Settings Updated";
    public const string AiConnectionTested = "AI Connection Tested";
    public const string DocumentDeleted = "Document Deleted";

    /// <summary>The category of an action (master spec §9.2). Unknown actions return "User".</summary>
    public static string CategoryOf(string action) => action switch
    {
        SchemaAssigned or SchemaRemoved or AllowAllEnabled or AllowAllDisabled => AdminAuditCategories.Permission,
        LoginSuccess or LoginFailure or PasswordResetRequested or PasswordResetByAdmin or PasswordResetCompleted
            or AiSettingsUpdated or AiConnectionTested => AdminAuditCategories.Security,
        SchemaCreated or SchemaUpdated or SchemaDeleted or SchemaCloned or SchemaPublished => AdminAuditCategories.Schema,
        DocumentDeleted => AdminAuditCategories.Document,
        _ when action.StartsWith(BoldIdp.Application.ApiIntake.ApiIntakeAudit.Prefix, StringComparison.Ordinal) => AdminAuditCategories.Security,
        _ => AdminAuditCategories.User
    };
}

/// <summary>What an event is about. Name is a snapshot taken when the event is written.</summary>
public sealed record AuditTarget(string Type, string? Id, string Name)
{
    public static AuditTarget None { get; } = new(string.Empty, null, string.Empty);

    public static AuditTarget ForUser(TenantUser user) => new("User", user.Id.ToString(), user.Name);

    public static AuditTarget ForSchema(string schemaId, string schemaName) => new("Schema", schemaId, schemaName);

    public static AuditTarget ForDocument(Guid documentId, string fileName) => new("Document", documentId.ToString(), fileName);
}

/// <summary>One admin audit event (master spec §9.1).</summary>
public sealed record AdminAuditEvent(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredOn,
    string Category,
    string Action,
    Guid? ActorUserId,
    string ActorName,
    string TargetType,
    string? TargetId,
    string TargetName,
    string? Details);

public interface IAdminAuditEventRepository
{
    Task AddAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default);

    /// <summary>Newest first. category null = all categories. page is 1-based.</summary>
    Task<(IReadOnlyList<AdminAuditEvent> Items, int Total)> ListAsync(Guid tenantId, string? category, int page, int pageSize, CancellationToken cancellationToken = default);
}

/// <summary>The single writer of admin audit events. Other services call WriteAsync; they never touch the repository.</summary>
public sealed class AdminAuditLog
{
    private readonly IAdminAuditEventRepository _events;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly ILogger<AdminAuditLog> _logger;

    public AdminAuditLog(IAdminAuditEventRepository events, ITenantProvider tenant, TimeProvider clock, ILogger<AdminAuditLog> logger)
    {
        _events = events;
        _tenant = tenant;
        _clock = clock;
        _logger = logger;
    }

    public async Task WriteAsync(string action, AdminActor actor, AuditTarget target, string? details = null, CancellationToken cancellationToken = default)
    {
        var auditEvent = new AdminAuditEvent(
            Guid.NewGuid(),
            _tenant.GetTenantId(),
            _clock.GetUtcNow(),
            AdminAuditActions.CategoryOf(action),
            action,
            actor.UserId,
            string.IsNullOrWhiteSpace(actor.Name) ? "Unknown user" : actor.Name,
            target.Type,
            target.Id,
            target.Name,
            string.IsNullOrWhiteSpace(details) ? null : details);
        await _events.AddAsync(auditEvent, cancellationToken);
        _logger.LogInformation("Admin audit: {Action} by {Actor} on {TargetType} {TargetId}", action, auditEvent.ActorName, target.Type, target.Id);
    }
}

public sealed record AuditEventDto(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Category,
    string Action,
    string ActorName,
    string TargetType,
    string TargetName,
    string? Details)
{
    public static AuditEventDto From(AdminAuditEvent e) =>
        new(e.Id, e.OccurredOn, e.Category, e.Action, e.ActorName, e.TargetType, e.TargetName, e.Details);
}

public sealed record AuditEventPageDto(IReadOnlyList<AuditEventDto> Items, int Page, int PageSize, int Total);

public sealed class AdminAuditQueryService
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    private readonly IAdminAuditEventRepository _events;
    private readonly ITenantProvider _tenant;

    public AdminAuditQueryService(IAdminAuditEventRepository events, ITenantProvider tenant)
    {
        _events = events;
        _tenant = tenant;
    }

    /// <summary>category: one of AdminAuditCategories.All (exact match); anything else means all. page min 1; pageSize clamped 1–100.</summary>
    public async Task<AuditEventPageDto> ListAsync(string? category, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var filter = AdminAuditCategories.All.Contains(category ?? string.Empty, StringComparer.Ordinal) ? category : null;
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var (items, total) = await _events.ListAsync(_tenant.GetTenantId(), filter, safePage, safeSize, cancellationToken);
        return new AuditEventPageDto(items.Select(AuditEventDto.From).ToArray(), safePage, safeSize, total);
    }
}
