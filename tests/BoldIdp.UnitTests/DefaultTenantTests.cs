using BoldIdp.Application;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class DefaultTenantTests
{
    [Fact]
    public void Default_tenant_has_the_agreed_id() => Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), DefaultTenant.Id);

    [Fact]
    public void Provider_returns_default_tenant() => Assert.Equal(DefaultTenant.Id, new DefaultTenantProvider().GetTenantId());

    [Fact]
    public void Guard_maps_null_and_empty_to_default_and_preserves_valid_ids()
    {
        var other = Guid.NewGuid();
        Assert.Equal(DefaultTenant.Id, TenantGuard.EnsureTenant((Guid?)null));
        Assert.Equal(DefaultTenant.Id, TenantGuard.EnsureTenant((Guid?)Guid.Empty));
        Assert.Equal(DefaultTenant.Id, TenantGuard.EnsureTenant(Guid.Empty));
        Assert.Equal(other, TenantGuard.EnsureTenant(other));
        Assert.Equal(other, TenantGuard.EnsureTenant((Guid?)other));
    }
}
