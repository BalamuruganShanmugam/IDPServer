using BoldIdp.Application;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>App:PublicUrl is the one address setting: links, mailbox redirect and allowed web app address follow from it.</summary>
public class PublicUrlTests
{
    private static IConfiguration Config(params (string Name, string? Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Name, s => s.Value)).Build();

    private static (IdentitySettings Identity, EmailIntakeOptions Email) Apply(IConfiguration configuration)
    {
        var identity = new IdentitySettings();
        var email = new EmailIntakeOptions();
        configuration.GetSection(IdentitySettings.SectionName).Bind(identity);
        configuration.GetSection(EmailIntakeOptions.SectionName).Bind(email);
        var defaults = new PublicUrlDefaults(configuration);
        defaults.PostConfigure(null, identity);
        defaults.PostConfigure(null, email);
        return (identity, email);
    }

    [Fact]
    public void One_Setting_Fills_Links_Redirect_And_Allowed_Address()
    {
        var configuration = Config(("App:PublicUrl", " https://idp.company.com/ "));
        var (identity, email) = Apply(configuration);

        Assert.Equal("https://idp.company.com", identity.EffectiveInvitationBaseUrl);
        Assert.Equal("https://idp.company.com", email.OAuth.RedirectBaseUrl);
        Assert.Equal("https://idp.company.com", Assert.Single(PublicUrl.AllowedOrigins(configuration)));
    }

    [Fact]
    public void Further_Origins_Are_Allowed_But_Sign_In_Always_Returns_To_The_Public_Address()
    {
        var configuration = Config(("App:PublicUrl", "https://idp.company.com"), ("EmailIntake:OAuth:RedirectBaseUrl", "https://old.company.com"),
            ("Cors:AllowedOrigins:0", "https://other.company.com/"), ("Cors:AllowedOrigins:1", "https://IDP.company.com"));

        Assert.Equal("https://idp.company.com", Apply(configuration).Email.OAuth.RedirectBaseUrl);
        Assert.Equal("https://other.company.com,https://IDP.company.com", string.Join(",", PublicUrl.AllowedOrigins(configuration)));
    }

    [Fact]
    public void The_Allowed_Address_Has_No_Path() =>
        Assert.Equal("https://company.com:8443", Assert.Single(PublicUrl.AllowedOrigins(Config(("App:PublicUrl", "https://company.com:8443/idp")))));

    [Fact]
    public void A_Missing_Or_Incomplete_Address_Is_Not_Used()
    {
        foreach (var value in new[] { null, "", "  ", "idp.company.com", "/idp", "ftp://idp.company.com", "https://*", "https://idp.company.com/?a=1" })
        {
            var configuration = Config(("App:PublicUrl", value));
            var (identity, email) = Apply(configuration);

            Assert.Null(PublicUrl.Get(configuration));
            Assert.Equal(IdentitySettings.DefaultInvitationBaseUrl, identity.EffectiveInvitationBaseUrl);
            Assert.Null(email.OAuth.RedirectBaseUrl);
            Assert.Empty(PublicUrl.AllowedOrigins(configuration));
        }
    }
}
