using BoldIdp.Domain.ApiIntake;
using Xunit;

namespace BoldIdp.UnitTests.ApiIntake;

/// <summary>S-009E domain rules: FR-05 rotation and grace, FR-06 signing on/off.</summary>
public sealed class ApiSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    private static ApiSource NewSource(bool signing = false) => ApiSource.Create(
        Guid.NewGuid(), "src_AAAAAAAAAAAAAAAAAAAAAAAA", new ApiSourceSettings(" AP Invoice API ", " Desc ", 50, new[] { "203.0.113.0/24" }),
        "hash1", "k001", signing ? "protected1" : null, signing ? "s001" : null, Now);

    [Fact]
    public void Create_trims_settings_and_starts_enabled()
    {
        var source = NewSource();
        Assert.Equal("AP Invoice API", source.Name);
        Assert.Equal("Desc", source.Description);
        Assert.True(source.Enabled);
        Assert.False(source.SigningEnabled);
        Assert.Null(source.HmacSecretProtected);
    }

    [Fact]
    public void Rotate_with_grace_keeps_previous_key_until_it_ends()
    {
        var source = NewSource();
        source.RotateApiKey("hash2", "k002", ApiGracePeriod.OneDay, Now);
        Assert.Equal("hash2", source.ApiKeyHash);
        Assert.Equal("hash1", source.PreviousApiKeyHash);
        Assert.True(source.IsPreviousApiKeyActive(Now.AddHours(23)));
        Assert.False(source.IsPreviousApiKeyActive(Now.AddHours(25)));
    }

    [Fact]
    public void Rotate_without_grace_clears_previous_key()
    {
        var source = NewSource();
        source.RotateApiKey("hash2", "k002", ApiGracePeriod.None, Now);
        Assert.Null(source.PreviousApiKeyHash);
        Assert.False(source.IsPreviousApiKeyActive(Now));
    }

    [Fact]
    public void Second_rotate_replaces_previous_key()
    {
        var source = NewSource();
        source.RotateApiKey("hash2", "k002", ApiGracePeriod.SevenDays, Now);
        source.RotateApiKey("hash3", "k003", ApiGracePeriod.OneHour, Now.AddMinutes(1));
        Assert.Equal("hash2", source.PreviousApiKeyHash);
        Assert.Equal(Now.AddMinutes(61), source.PreviousApiKeyExpiresOn);
    }

    [Fact]
    public void Revoke_previous_key_ends_grace_period()
    {
        var source = NewSource();
        source.RotateApiKey("hash2", "k002", ApiGracePeriod.OneDay, Now);
        source.RevokePreviousApiKey(Now);
        Assert.False(source.IsPreviousApiKeyActive(Now));
    }

    [Fact]
    public void Disable_signing_deletes_secrets_and_rotate_then_throws()
    {
        var source = NewSource(signing: true);
        source.RotateHmacSecret("protected2", "s002", ApiGracePeriod.OneDay, Now);
        source.DisableSigning(Now);
        Assert.False(source.SigningEnabled);
        Assert.Null(source.HmacSecretProtected);
        Assert.Null(source.PreviousHmacSecretProtected);
        Assert.Throws<InvalidOperationException>(() => source.RotateHmacSecret("p3", "s003", ApiGracePeriod.None, Now));
    }

    [Fact]
    public void Snapshot_round_trip_keeps_every_field()
    {
        var source = NewSource(signing: true);
        source.RotateApiKey("hash2", "k002", ApiGracePeriod.OneDay, Now);
        var copy = ApiSource.FromSnapshot(source.ToSnapshot());
        Assert.Equal(source.ToSnapshot() with { AllowedIpRanges = Array.Empty<string>() }, copy.ToSnapshot() with { AllowedIpRanges = Array.Empty<string>() });
        Assert.Equal(source.AllowedIpRanges, copy.AllowedIpRanges);
    }
}
