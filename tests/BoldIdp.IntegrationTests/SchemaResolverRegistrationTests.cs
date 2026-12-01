using BoldIdp.Application.Processing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class SchemaResolverRegistrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SchemaResolverRegistrationTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public void Resolver_And_Engine_Are_Registered_As_Singletons_And_Resolve_Metadata()
    {
        var a = _factory.Services.GetRequiredService<ISchemaResolver>();
        Assert.Same(a, _factory.Services.GetRequiredService<ISchemaResolver>());
        Assert.Same(_factory.Services.GetRequiredService<ISchemaMatchEngine>(), _factory.Services.GetRequiredService<ISchemaMatchEngine>());

        var m = a.Resolve("passport");
        Assert.Equal("Passport Processing", m.SchemaName);
        Assert.Equal("1.0", m.SchemaVersion.ToString());
        Assert.Equal("System", m.SchemaSource.ToString());
    }
}
