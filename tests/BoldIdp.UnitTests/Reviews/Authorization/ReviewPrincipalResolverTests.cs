using System.Security.Claims;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Errors;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Authorization;

public sealed class ReviewPrincipalResolverTests
{
    private static readonly Guid Tenant = BoldIdp.Application.DefaultTenant.Id;
    private static readonly Guid User = Guid.NewGuid();
    private readonly ReviewPrincipalResolver _resolver = new(new BoldIdp.Application.DefaultTenantProvider());

    private static ClaimsPrincipal Principal(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    [Fact]
    public void Resolves_tenant_user_and_permissions()
    {
        var ctx = _resolver.Resolve(Principal(
            new Claim("tenant_id", Tenant.ToString()), new Claim(ClaimTypes.NameIdentifier, User.ToString()),
            new Claim(ReviewPermissions.ClaimType, ReviewPermissions.Read), new Claim(ReviewPermissions.ClaimType, ReviewPermissions.Work)));
        Assert.Equal(Tenant, ctx.TenantId);
        Assert.Equal(User, ctx.UserId);
        Assert.Equal(User, ctx.RequireUserId());
        Assert.Contains(ReviewPermissions.Work, ctx.Permissions);
    }

    [Fact]
    public void Falls_back_to_tid_and_sub_claims()
    {
        var ctx = _resolver.Resolve(Principal(new Claim("tid", Tenant.ToString()), new Claim("sub", User.ToString())));
        Assert.Equal((Tenant, (Guid?)User), (ctx.TenantId, ctx.UserId));
    }

    [Fact]
    public void Unauthenticated_principal_is_401()
        => Assert.Throws<ReviewUnauthorizedException>(() => _resolver.Resolve(new ClaimsPrincipal(new ClaimsIdentity())));

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("8f2b1b2a-1fb5-4e1f-9c1f-7f1e5f4d2c01")]
    public void Tenant_claim_is_ignored_and_default_tenant_is_used(string? tenant)
    {
        var claims = tenant is null ? Array.Empty<Claim>() : new[] { new Claim("tenant_id", tenant) };
        Assert.Equal(Tenant, _resolver.Resolve(Principal(claims)).TenantId);
    }

    [Fact]
    public void Non_guid_subject_yields_no_user_and_RequireUserId_is_401()
    {
        var ctx = _resolver.Resolve(Principal(new Claim("tenant_id", Tenant.ToString()), new Claim("sub", "admin")));
        Assert.Null(ctx.UserId);
        Assert.Throws<ReviewUnauthorizedException>(() => ctx.RequireUserId());
    }
}
