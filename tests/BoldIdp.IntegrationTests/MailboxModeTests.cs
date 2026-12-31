using BoldIdp.Application.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Customers always get real mailboxes; simulated ones exist only in development.</summary>
public sealed class MailboxModeTests
{
    [Theory]
    [InlineData("Production", null, true)]
    [InlineData("Production", "Fake", true)]
    [InlineData("Staging", "Fake", true)]
    [InlineData("Development", "Fake", false)]
    [InlineData("Development", "Live", true)]
    public void Simulated_mailboxes_exist_only_in_development(string environment, string? mode, bool live)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("Database:AllowInMemory", "true");
            b.UseSetting("Integrations:SecretEncryptionKey", Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()));
            if (mode is not null)
            {
                b.UseSetting("EmailIntake:ConnectorMode", mode);
            }
        });

        Assert.Equal(live, factory.Services.GetRequiredService<IOptions<EmailIntakeOptions>>().Value.IsLive);
        Assert.Equal(live, factory.Services.GetService<FakeMailboxStore>() is null);
    }
}
