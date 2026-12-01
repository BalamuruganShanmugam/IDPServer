namespace BoldIdp.Application;

// TEMPORARY
// Remove when SDK-015 Multi-Tenant Framework is implemented.
/// <summary>Single source of truth for the tenant the platform runs under until multi-tenancy exists (ST-001).</summary>
public static class DefaultTenant
{
    public static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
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
