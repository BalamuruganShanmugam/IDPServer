using System.Security.Cryptography;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class EnvironmentVariableTests
{
    private static AesGcmSecretProtector NewProtector() => new(RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData("SAP_PASSWORD", true)]
    [InlineData("A1", true)]
    [InlineData("sap_password", false)]
    [InlineData("1ABC", false)]
    [InlineData("HAS SPACE", false)]
    [InlineData("", false)]
    public void IsValidName_applies_upper_case_rule(string name, bool expected) =>
        Assert.Equal(expected, EnvironmentVariable.IsValidName(name));

    [Fact]
    public void IsValidName_rejects_names_over_max_length() =>
        Assert.False(EnvironmentVariable.IsValidName(new string('A', EnvironmentVariable.MaxNameLength + 1)));

    [Fact]
    public void ParseReference_returns_name_for_env_prefix()
    {
        Assert.Equal("DB_PASSWORD", EnvironmentVariable.ParseReference("env:DB_PASSWORD"));
        Assert.Equal("env:DB_PASSWORD", EnvironmentVariable.ToReference("DB_PASSWORD"));
    }

    [Theory]
    [InlineData("DB_PASSWORD")]
    [InlineData("env:")]
    [InlineData("env:lower")]
    [InlineData(null)]
    public void ParseReference_returns_null_for_non_references(string? value) =>
        Assert.Null(EnvironmentVariable.ParseReference(value));

    [Fact]
    public void Protect_then_Unprotect_round_trips()
    {
        var protector = NewProtector();
        var cipher = protector.Protect("s3cr3t-päss");

        Assert.DoesNotContain("s3cr3t", cipher);
        Assert.Equal("s3cr3t-päss", protector.Unprotect(cipher));
    }

    [Fact]
    public void Protect_uses_a_fresh_nonce_each_time()
    {
        var protector = NewProtector();
        Assert.NotEqual(protector.Protect("same"), protector.Protect("same"));
    }

    [Fact]
    public void Unprotect_rejects_tampered_data()
    {
        var protector = NewProtector();
        var payload = Convert.FromBase64String(protector.Protect("value"));
        payload[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(Convert.ToBase64String(payload)));
    }

    [Fact]
    public void Unprotect_rejects_data_from_another_key()
    {
        var cipher = NewProtector().Protect("value");

        Assert.ThrowsAny<CryptographicException>(() => NewProtector().Unprotect(cipher));
    }

    [Fact]
    public void Constructor_rejects_wrong_key_length() =>
        Assert.Throws<ArgumentException>(() => new AesGcmSecretProtector(new byte[16]));
}
