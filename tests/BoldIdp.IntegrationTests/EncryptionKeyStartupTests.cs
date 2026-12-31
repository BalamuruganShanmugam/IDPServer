using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>0001: outside local development the API does not start without its own encryption key, instead of failing when the first secret is saved.</summary>
public sealed class EncryptionKeyStartupTests
{
    private static WebApplicationFactory<Program> Server(string environment, string? key) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("Database:AllowInMemory", "true");
            b.UseSetting("Audit:Integrity:ActiveKeyId", "test");
            b.UseSetting("Audit:Integrity:Keys:test", Key(1));
            b.UseSetting("Integrations:SecretEncryptionKey", key);
        });

    private static string Key(byte start) => Convert.ToBase64String(Enumerable.Range(start, 32).Select(i => (byte)i).ToArray());

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Production", "  ")]
    [InlineData("Staging", null)]
    public void The_server_refuses_to_start_without_an_encryption_key(string environment, string? key)
    {
        using var factory = Server(environment, key);

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Integrations:SecretEncryptionKey is not set", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_production_the_encryption_key_is_the_only_key_needed()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Database:AllowInMemory", "true");
            b.UseSetting("Integrations:SecretEncryptionKey", Key(40));
        });

        Assert.True((await factory.CreateClient().GetAsync("/health/live")).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task The_server_starts_with_a_key_and_in_development_also_without(string environment)
    {
        using var factory = Server(environment, environment == "Production" ? Key(40) : null);

        Assert.True((await factory.CreateClient().GetAsync("/health/live")).IsSuccessStatusCode);
    }
}
