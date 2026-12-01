using BoldIdp.Application.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class IdentityRegistrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public IdentityRegistrationTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public void Identity_Services_Are_Registered()
    {
        var services = _factory.Services;
        Assert.NotNull(services.GetService<ITenantUserRepository>());
        Assert.NotNull(services.GetService<IAuthSessionStore>());
        Assert.NotNull(services.GetService<IUserPasswordHasher>());
        Assert.NotNull(services.GetService<ISecureTokenService>());
        Assert.NotNull(services.GetService<IInvitationEmailSender>());
        Assert.NotNull(services.GetService<InMemoryInvitationOutbox>());
        Assert.NotNull(services.GetService<UserMutationGate>());
        using var scope = services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetService<ISchemaOptionsSource>());
    }

    [Fact]
    public void Development_Settings_Are_Bound()
    {
        var settings = _factory.Services.GetRequiredService<IOptions<IdentitySettings>>().Value;
        Assert.True(settings.AllowPlaceholderAuthentication);
        Assert.Equal("john@bold-idp.local", settings.BootstrapAdmin.Email);
        Assert.Equal("http://localhost:5173", settings.EffectiveInvitationBaseUrl);
    }

    [Fact]
    public async Task Schema_Options_Come_From_The_Catalog()
    {
        using var scope = _factory.Services.CreateScope();
        var options = await scope.ServiceProvider.GetRequiredService<ISchemaOptionsSource>().ListAsync();
        Assert.All(options, o =>
        {
            Assert.False(string.IsNullOrWhiteSpace(o.Id));
            Assert.False(string.IsNullOrWhiteSpace(o.Name));
        });
    }
}
