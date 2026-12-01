using System.Net;
using System.Text;
using BoldIdp.Application.ApiIntake;
using Xunit;

namespace BoldIdp.UnitTests.ApiIntake;

/// <summary>S-009E credential, signature, IP and file-type rules.</summary>
public sealed class ApiIntakeSecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("--b\r\nhello\r\n--b--\r\n");

    [Fact]
    public void Generated_values_have_the_documented_shape()
    {
        var key = ApiCredentialGenerator.NewApiKey();
        var secret = ApiCredentialGenerator.NewHmacSecret();
        var id = ApiCredentialGenerator.NewPublicId();
        Assert.StartsWith("bdi_", key);
        Assert.Equal(44, key.Length);
        Assert.StartsWith("bdi_hs_", secret);
        Assert.Equal(47, secret.Length);
        Assert.True(ApiCredentialGenerator.IsPublicId(id));
        Assert.True(key[4..].All(char.IsAsciiLetterOrDigit));
        Assert.NotEqual(key, ApiCredentialGenerator.NewApiKey());
        Assert.Equal("Vn3Q", ApiCredentialGenerator.Last4("bdi_xxxxVn3Q"));
    }

    [Theory]
    [InlineData("src_7b2ec41Kq9ZtP3mWx8LdR5Vn", true)]
    [InlineData("src_short", false)]
    [InlineData("SRC_7b2ec41Kq9ZtP3mWx8LdR5Vn", false)]
    [InlineData("src_7b2ec41Kq9ZtP3mWx8LdR5V!", false)]
    [InlineData(null, false)]
    public void IsPublicId(string? value, bool expected) => Assert.Equal(expected, ApiCredentialGenerator.IsPublicId(value));

    [Fact]
    public void Api_key_comparer_matches_only_equal_hashes()
    {
        Assert.True(ApiKeyComparer.Matches("abc123", "abc123"));
        Assert.False(ApiKeyComparer.Matches("abc123", "abc124"));
        Assert.False(ApiKeyComparer.Matches("abc123", null));
    }

    [Fact]
    public void Signature_valid_with_current_or_previous_secret()
    {
        var ts = Now.ToUnixTimeSeconds().ToString();
        var signature = HmacSignatureVerifier.Compute("bdi_hs_old", ts, Body);
        Assert.Equal(SignatureCheck.Valid, HmacSignatureVerifier.Check(ts, signature, Body, new[] { "bdi_hs_new", "bdi_hs_old" }, Now));
        Assert.Equal(SignatureCheck.Invalid, HmacSignatureVerifier.Check(ts, signature, Body, new[] { "bdi_hs_new" }, Now));
    }

    [Fact]
    public void Signature_rules()
    {
        var ts = Now.ToUnixTimeSeconds().ToString();
        var secrets = new[] { "bdi_hs_secret" };
        var good = HmacSignatureVerifier.Compute("bdi_hs_secret", ts, Body);
        Assert.Equal(SignatureCheck.Missing, HmacSignatureVerifier.Check(null, good, Body, secrets, Now));
        Assert.Equal(SignatureCheck.Missing, HmacSignatureVerifier.Check(ts, " ", Body, secrets, Now));
        Assert.Equal(SignatureCheck.Invalid, HmacSignatureVerifier.Check(ts, good, Encoding.UTF8.GetBytes("tampered"), secrets, Now));
        Assert.Equal(SignatureCheck.Invalid, HmacSignatureVerifier.Check("abc", good, Body, secrets, Now));
        Assert.Equal(SignatureCheck.Invalid, HmacSignatureVerifier.Check(ts, good.Replace("sha256=", "md5="), Body, secrets, Now));
        Assert.Equal(SignatureCheck.Valid, HmacSignatureVerifier.Check(ts, good.ToUpperInvariant().Replace("SHA256=", "sha256="), Body, secrets, Now));
        Assert.Equal(SignatureCheck.Valid, HmacSignatureVerifier.Check(ts, good, Body, secrets, Now.AddSeconds(299)));
        Assert.Equal(SignatureCheck.Expired, HmacSignatureVerifier.Check(ts, good, Body, secrets, Now.AddSeconds(301)));
        Assert.Equal(SignatureCheck.Expired, HmacSignatureVerifier.Check(ts, good, Body, secrets, Now.AddSeconds(-301)));
    }

    [Theory]
    [InlineData("203.0.113.0/24", true)]
    [InlineData("198.51.100.17", true)]
    [InlineData(" 2001:db8::/32 ", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("10.0.0.1/8", false)]
    [InlineData("10.1", false)]
    [InlineData("300.1.1.1", false)]
    [InlineData("10.0.0.0/33", false)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public void Ip_entry_parsing(string value, bool expected) => Assert.Equal(expected, IpAllowList.TryParse(value, out _));

    [Fact]
    public void Ip_allow_list_rules()
    {
        var ranges = new[] { "203.0.113.0/24", "2001:db8::/32" };
        Assert.True(IpAllowList.Allows(Array.Empty<string>(), null));
        Assert.True(IpAllowList.Allows(ranges, IPAddress.Parse("203.0.113.40")));
        Assert.True(IpAllowList.Allows(ranges, IPAddress.Parse("203.0.113.40").MapToIPv6()));
        Assert.True(IpAllowList.Allows(ranges, IPAddress.Parse("2001:db8::5")));
        Assert.False(IpAllowList.Allows(ranges, IPAddress.Parse("192.0.2.77")));
        Assert.False(IpAllowList.Allows(ranges, null));
        Assert.Equal("198.51.100.17/32", IpAllowList.Normalize("198.51.100.17"));
    }

    [Fact]
    public void Caller_ip_uses_forwarded_for_only_behind_a_trusted_proxy()
    {
        var proxy = IPAddress.Parse("172.18.0.5");
        var trusted = new[] { "172.16.0.0/12" };
        Assert.Equal(proxy, CallerIpResolver.Resolve(proxy, "203.0.113.40", Array.Empty<string>()));
        Assert.Equal(IPAddress.Parse("203.0.113.40"), CallerIpResolver.Resolve(proxy, "203.0.113.40", trusted));
        Assert.Equal(IPAddress.Parse("203.0.113.40"), CallerIpResolver.Resolve(proxy, "1.2.3.4, 203.0.113.40, 172.18.0.9", trusted));
        Assert.Equal(IPAddress.Parse("198.51.100.1"), CallerIpResolver.Resolve(IPAddress.Parse("198.51.100.1"), "203.0.113.40", trusted));
    }

    [Fact]
    public void File_type_comes_from_content()
    {
        Assert.Equal(InboundFileKind.Pdf, InboundFileSniffer.Detect(Encoding.ASCII.GetBytes("%PDF-1.7\n...")));
        Assert.Equal(InboundFileKind.Pdf, InboundFileSniffer.Detect(Encoding.ASCII.GetBytes("\n\n%PDF-1.4")));
        Assert.Equal(InboundFileKind.Png, InboundFileSniffer.Detect(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }));
        Assert.Equal(InboundFileKind.Jpeg, InboundFileSniffer.Detect(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.Equal(InboundFileKind.Unsupported, InboundFileSniffer.Detect(new byte[] { 0x50, 0x4B, 0x03, 0x04 }));
        Assert.Equal(InboundFileKind.Unsupported, InboundFileSniffer.Detect(new byte[] { 0x49, 0x49, 0x2A, 0x00 }));
        Assert.Equal(InboundFileKind.Unsupported, InboundFileSniffer.Detect(Array.Empty<byte>()));
    }

    [Theory]
    [InlineData("C:\\scans\\inv-1001.PDF", InboundFileKind.Pdf, "inv-1001.pdf")]
    [InlineData("../../evil.exe", InboundFileKind.Png, "evil.png")]
    [InlineData("photo.jpeg", InboundFileKind.Jpeg, "photo.jpg")]
    [InlineData("", InboundFileKind.Jpeg, "document.jpg")]
    [InlineData(null, InboundFileKind.Pdf, "document.pdf")]
    public void Safe_file_name(string? name, InboundFileKind kind, string expected) => Assert.Equal(expected, InboundFileSniffer.SafeFileName(name, kind));
}
