using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Domain.ApiIntake;

namespace BoldIdp.Application.ApiIntake;

/// <summary>Random public ids, API keys and HMAC secrets (base62, from the platform CSPRNG).</summary>
public static class ApiCredentialGenerator
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    public static string NewPublicId() => ApiIntakeRules.PublicIdPrefix + Random(ApiIntakeRules.PublicIdRandomLength);

    public static string NewApiKey() => ApiIntakeRules.ApiKeyPrefix + Random(ApiIntakeRules.ApiKeyRandomLength);

    public static string NewHmacSecret() => ApiIntakeRules.HmacSecretPrefix + Random(ApiIntakeRules.HmacSecretRandomLength);

    public static string Last4(string value) => value.Length <= 4 ? value : value[^4..];

    /// <summary>True when the value has the public id shape. Anything else is rejected before any lookup.</summary>
    public static bool IsPublicId(string? value) =>
        value is not null
        && value.Length == ApiIntakeRules.PublicIdPrefix.Length + ApiIntakeRules.PublicIdRandomLength
        && value.StartsWith(ApiIntakeRules.PublicIdPrefix, StringComparison.Ordinal)
        && value[ApiIntakeRules.PublicIdPrefix.Length..].All(char.IsAsciiLetterOrDigit);

    private static string Random(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(chars);
    }
}

/// <summary>Constant-time comparison of two lower-case hex hashes.</summary>
public static class ApiKeyComparer
{
    public static bool Matches(string presentedHash, string? storedHash) =>
        !string.IsNullOrEmpty(storedHash)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(presentedHash), Encoding.ASCII.GetBytes(storedHash));
}

public enum SignatureCheck
{
    Valid = 0,
    Missing = 1,
    Expired = 2,
    Invalid = 3
}

/// <summary>
/// FR-10. Signed bytes = UTF-8("{timestamp}.") + raw body. Key = UTF-8 bytes of the whole secret string.
/// Header: "X-Signature: sha256=&lt;lowercase hex&gt;". Timestamp: Unix seconds, accepted within ±300 s.
/// </summary>
public static class HmacSignatureVerifier
{
    public const string Prefix = "sha256=";

    public static SignatureCheck Check(string? timestamp, string? signature, ReadOnlySpan<byte> body, IReadOnlyList<string> secrets, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(signature))
        {
            return SignatureCheck.Missing;
        }

        var stamp = timestamp.Trim();
        if (!long.TryParse(stamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return SignatureCheck.Invalid;
        }

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > ApiIntakeRules.SignatureWindowSeconds)
        {
            return SignatureCheck.Expired;
        }

        var value = signature.Trim();
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return SignatureCheck.Invalid;
        }

        byte[] presented;
        try
        {
            presented = Convert.FromHexString(value[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return SignatureCheck.Invalid;
        }

        var signed = SignedBytes(stamp, body);
        foreach (var secret in secrets)
        {
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
            if (CryptographicOperations.FixedTimeEquals(expected, presented))
            {
                return SignatureCheck.Valid;
            }
        }

        return SignatureCheck.Invalid;
    }

    /// <summary>What a caller sends. Used by tests and the documentation samples.</summary>
    public static string Compute(string secret, string timestamp, ReadOnlySpan<byte> body) =>
        Prefix + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), SignedBytes(timestamp, body))).ToLowerInvariant();

    private static byte[] SignedBytes(string timestamp, ReadOnlySpan<byte> body)
    {
        var head = Encoding.UTF8.GetBytes(timestamp + ".");
        var all = new byte[head.Length + body.Length];
        head.CopyTo(all, 0);
        body.CopyTo(all.AsSpan(head.Length));
        return all;
    }
}

/// <summary>SR-08. Entries are an IPv4/IPv6 address or a CIDR range with zero host bits ("203.0.113.0/24", "198.51.100.17", "2001:db8::/32").</summary>
public static class IpAllowList
{
    public static bool TryParse(string? value, out IPNetwork network)
    {
        network = default;
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return false;
        }

        var slash = text.IndexOf('/');
        var addressPart = slash < 0 ? text : text[..slash];
        if (!IPAddress.TryParse(addressPart, out var address))
        {
            return false;
        }

        // IPAddress.TryParse accepts short IPv4 forms such as "10.1"; require four parts.
        if (address.AddressFamily == AddressFamily.InterNetwork && addressPart.Count(c => c == '.') != 3)
        {
            return false;
        }

        if (slash < 0)
        {
            text += address.AddressFamily == AddressFamily.InterNetworkV6 ? "/128" : "/32";
        }

        if (!IPNetwork.TryParse(text, out network))
        {
            return false;
        }

        // Host bits must be zero: "10.0.0.1/8" is rejected, "10.0.0.0/8" is accepted.
        return network.BaseAddress.Equals(address);
    }

    /// <summary>Canonical text of a valid entry (for example "198.51.100.17/32"), or null when it is not valid.</summary>
    public static string? Normalize(string? value) => TryParse(value, out var network) ? network.ToString() : null;

    /// <summary>An empty list allows every address.</summary>
    public static bool Allows(IReadOnlyList<string> ranges, IPAddress? caller)
    {
        if (ranges.Count == 0)
        {
            return true;
        }

        if (caller is null)
        {
            return false;
        }

        var address = caller.IsIPv4MappedToIPv6 ? caller.MapToIPv4() : caller;
        foreach (var range in ranges)
        {
            if (TryParse(range, out var network) && network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// SR-08. The caller address is the connection address, unless the connection comes from a trusted proxy (ApiIntake:TrustedProxies);
/// then X-Forwarded-For is read from right to left and the first address that is not a trusted proxy is the caller.
/// </summary>
public static class CallerIpResolver
{
    public static IPAddress? Resolve(IPAddress? remote, string? forwardedFor, IReadOnlyList<string> trustedProxies)
    {
        var current = Normalize(remote);
        if (current is null || trustedProxies.Count == 0 || !IpAllowList.Allows(trustedProxies, current) || string.IsNullOrWhiteSpace(forwardedFor))
        {
            return current;
        }

        var hops = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            if (!IPAddress.TryParse(hops[i], out var hop))
            {
                return current;
            }

            hop = Normalize(hop)!;
            if (!IpAllowList.Allows(trustedProxies, hop))
            {
                return hop;
            }

            current = hop;
        }

        return current;
    }

    private static IPAddress? Normalize(IPAddress? address) =>
        address is null ? null : address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}

public enum InboundFileKind
{
    Unsupported = 0,
    Pdf = 1,
    Jpeg = 2,
    Png = 3
}

/// <summary>FR-15. The type comes from the first bytes, never from the file name or the declared content type.</summary>
public static class InboundFileSniffer
{
    public static readonly IReadOnlyList<string> FileTypeNames = new[] { "PDF", "JPG", "PNG" };

    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static InboundFileKind Detect(ReadOnlySpan<byte> content)
    {
        if (content.Length >= PngMagic.Length && content[..PngMagic.Length].SequenceEqual(PngMagic))
        {
            return InboundFileKind.Png;
        }

        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            return InboundFileKind.Jpeg;
        }

        // PDF readers accept "%PDF-" anywhere in the first 1024 bytes.
        var head = content[..Math.Min(content.Length, 1024)];
        return head.IndexOf(PdfMagic) >= 0 ? InboundFileKind.Pdf : InboundFileKind.Unsupported;
    }

    public static string ContentType(InboundFileKind kind) => kind switch
    {
        InboundFileKind.Pdf => "application/pdf",
        InboundFileKind.Jpeg => "image/jpeg",
        InboundFileKind.Png => "image/png",
        _ => "application/octet-stream"
    };

    public static string Extension(InboundFileKind kind) => kind switch
    {
        InboundFileKind.Pdf => ".pdf",
        InboundFileKind.Jpeg => ".jpg",
        InboundFileKind.Png => ".png",
        _ => string.Empty
    };

    /// <summary>The caller's base name (folders and unsafe characters removed, at most 200 characters) + the extension of the detected type.</summary>
    public static string SafeFileName(string? fileName, InboundFileKind kind)
    {
        var name = (fileName ?? string.Empty).Replace('\\', '/');
        name = Path.GetFileNameWithoutExtension(name[(name.LastIndexOf('/') + 1)..]);
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            name = "document";
        }

        if (name.Length > 200)
        {
            name = name[..200];
        }

        return name + Extension(kind);
    }
}
