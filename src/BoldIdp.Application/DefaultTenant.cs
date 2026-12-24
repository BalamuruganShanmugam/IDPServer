namespace BoldIdp.Application;

// TEMPORARY
// Remove when SDK-015 Multi-Tenant Framework is implemented.
/// <summary>Single source of truth for the tenant the platform runs under until multi-tenancy exists (ST-001).</summary>
public static class DefaultTenant
{
    public static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The fixed ID that destinations, email sources and exports are stored under. They belong to the organisation <see cref="Id"/>.</summary>
    public static readonly Guid IntegrationsId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    /// <summary>Whose environment variables a stored record may use: the organisation's, also for records stored under <see cref="IntegrationsId"/>.</summary>
    public static Guid VariablesOwner(Guid tenantId) => tenantId == IntegrationsId ? Id : tenantId;
}

// TEMPORARY
// Remove when SDK-015 Multi-Tenant Framework is implemented.
/// <summary>The only way application code resolves the current tenant (ST-002).</summary>
public interface ITenantProvider
{
    Guid GetTenantId();
}

// TEMPORARY
// Remove when SDK-015 Multi-Tenant Framework is implemented.
public sealed class DefaultTenantProvider : ITenantProvider
{
    public Guid GetTenantId() => DefaultTenant.Id;
}

// TEMPORARY
// Remove when SDK-015 Multi-Tenant Framework is implemented.
/// <summary>Normalizes missing tenants: null or Guid.Empty becomes the default tenant, any other value is preserved (ST-003).</summary>
public static class TenantGuard
{
    public static Guid EnsureTenant(Guid? tenantId) => tenantId is { } id && id != Guid.Empty ? id : DefaultTenant.Id;

    public static Guid EnsureTenant(Guid tenantId) => tenantId == Guid.Empty ? DefaultTenant.Id : tenantId;
}
