using BoldIdp.Application;
using BoldIdp.Application.Reviews.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>F1: invalid integrity configuration must fail fast at startup.</summary>
public class AuditIntegrityOptionsValidatorTests
{
    private static string Key(int bytes = 32) => Convert.ToBase64String(new byte[bytes].Select((_, i) => (byte)(i + 1)).ToArray());

    private static ValidateOptionsResult Validate(AuditIntegrityOptions o) => new AuditIntegrityOptionsValidator().Validate(null, o);

    [Fact]
    public void Strong_Configured_Key_Passes() =>
        Assert.True(Validate(new AuditIntegrityOptions { ActiveKeyId = "k1", Keys = { ["k1"] = Key() } }).Succeeded);

    [Fact]
    public void Missing_Key_Fails() => Assert.True(Validate(new AuditIntegrityOptions()).Failed);

    [Fact]
    public void Empty_Key_Fails() => Assert.True(Validate(new AuditIntegrityOptions { ActiveKeyId = "k1", Keys = { ["k1"] = " " } }).Failed);

    [Fact]
    public void Weak_Key_Fails() => Assert.True(Validate(new AuditIntegrityOptions { ActiveKeyId = "k1", Keys = { ["k1"] = Key(16) } }).Failed);

    [Fact]
    public void Non_Base64_Key_Fails() => Assert.True(Validate(new AuditIntegrityOptions { ActiveKeyId = "k1", Keys = { ["k1"] = "not base64!!" } }).Failed);

    [Fact]
    public void Unknown_Or_Missing_Active_Key_Fails()
    {
        Assert.True(Validate(new AuditIntegrityOptions { ActiveKeyId = "other", Keys = { ["k1"] = Key() } }).Failed);
        Assert.True(Validate(new AuditIntegrityOptions { Keys = { ["k1"] = Key() } }).Failed);
    }

    [Fact]
    public void Ephemeral_Key_Allowed_Only_When_Explicit() =>
        Assert.True(Validate(new AuditIntegrityOptions { AllowEphemeralKey = true }).Succeeded);

    private static ServiceProvider Provider(Dictionary<string, string?> config)
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(config).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(cfg);
        services.AddOptions<AuditIntegrityOptions>().BindConfiguration(AuditIntegrityOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AuditIntegrityOptions>, AuditIntegrityOptionsValidator>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Startup_Validation_Passes_For_Valid_Configuration()
    {
        using var sp = Provider(new() { ["Audit:Integrity:ActiveKeyId"] = "k1", ["Audit:Integrity:Keys:k1"] = Key() });
        Assert.Equal("k1", sp.GetRequiredService<IOptions<AuditIntegrityOptions>>().Value.ActiveKeyId);
    }

    [Fact]
    public void Startup_Validation_Rejects_Invalid_Configuration()
    {
        using var sp = Provider(new() { ["Audit:Integrity:ActiveKeyId"] = "k1", ["Audit:Integrity:Keys:k1"] = Key(8) });
        Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<AuditIntegrityOptions>>().Value);
    }
}
