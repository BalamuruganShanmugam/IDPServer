using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Domain.Reviews;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>An installation needs only Integrations:SecretEncryptionKey; configured audit keys keep working unchanged.</summary>
public class AuditIntegrityDerivedKeyTests
{
    private const string Master = "Integrations:SecretEncryptionKey";

    private static string Key(byte seed, int bytes = 32) => Convert.ToBase64String(Enumerable.Repeat(seed, bytes).ToArray());

    private static AuditIntegrityOptions Resolve(params (string Name, string? Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Name, s => s.Value)).Build());
        services.AddOptions<AuditIntegrityOptions>().BindConfiguration(AuditIntegrityOptions.SectionName);
        services.AddSingleton<IPostConfigureOptions<AuditIntegrityOptions>, AuditIntegrityDerivedKey>();
        services.AddSingleton<IValidateOptions<AuditIntegrityOptions>, AuditIntegrityOptionsValidator>();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<AuditIntegrityOptions>>().Value;
    }

    private static AuditIntegrityService Service(params (string Name, string? Value)[] settings) => new(Options.Create(Resolve(settings)));

    private static ReviewAudit Entry() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "FieldModified", null, DateTime.UtcNow, new Dictionary<string, string> { ["a"] = "1" });

    [Fact]
    public void Only_The_Encryption_Key_Is_Needed_And_Entries_Still_Verify_After_A_Restart()
    {
        var signed = Service((Master, Key(1))).Sign(Entry());

        var restarted = Service((Master, Key(1)));

        Assert.StartsWith(AuditIntegrityDerivedKey.KeyIdPrefix, signed.SignatureKeyId);
        Assert.True(restarted.Verify(signed));
        Assert.False(restarted.Verify(signed with { EventType = "Changed" }));
    }

    [Fact]
    public void Derived_Key_Never_Changes_Between_Releases()
    {
        var options = Resolve((Master, Key(1)));

        Assert.Equal("derived-ce18f702", options.ActiveKeyId);
        Assert.Equal("Xrt9mjklkbN+AVMSlaZ3ylzfV1k6ae/8duXHpsLr3uI=", options.Keys[options.ActiveKeyId!]);
    }

    [Fact]
    public void Another_Encryption_Key_Does_Not_Verify_Older_Entries() =>
        Assert.False(Service((Master, Key(2))).Verify(Service((Master, Key(1))).Sign(Entry())));

    [Fact]
    public void Configured_Audit_Keys_Are_Used_Unchanged()
    {
        var options = Resolve((Master, Key(1)), ("Audit:Integrity:ActiveKeyId", "k1"), ("Audit:Integrity:Keys:k1", Key(9)));

        Assert.Equal("k1", options.ActiveKeyId);
        Assert.Equal(Key(9), Assert.Single(options.Keys).Value);
    }

    [Fact]
    public void Half_Configured_Audit_Keys_Are_Still_Refused()
    {
        Assert.Throws<OptionsValidationException>(() => Resolve((Master, Key(1)), ("Audit:Integrity:ActiveKeyId", "k1")));
        Assert.Throws<OptionsValidationException>(() => Resolve((Master, Key(1)), ("Audit:Integrity:Keys:k1", Key(9))));
    }

    [Fact]
    public void Missing_Or_Weak_Encryption_Key_Gives_No_Audit_Key()
    {
        foreach (var master in new[] { null, "  ", "a plain text password", Key(1, 16) })
        {
            var error = Assert.Throws<OptionsValidationException>(() => Resolve((Master, master)));
            Assert.Contains(Master, error.Message, StringComparison.Ordinal);
        }
    }
}
