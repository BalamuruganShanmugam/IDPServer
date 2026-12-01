using System.Text.RegularExpressions;

namespace BoldIdp.Domain.Integrations;

/// <summary>
/// A tenant-scoped named secret or setting. Destinations reference it as <c>env:NAME</c>.
/// The value is write-only: it is stored encrypted and never returned by read APIs.
/// </summary>
public sealed class EnvironmentVariable
{
    public const int MaxNameLength = 100;

    private static readonly Regex NamePattern = new("^[A-Z][A-Z0-9_]*$", RegexOptions.Compiled);

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid TenantId { get; set; }

    /// <summary>Upper-case name, for example SAP_PASSWORD. Unique per tenant.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Base64 of nonce, ciphertext and tag produced by the secret protector.</summary>
    public string EncryptedValue { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public string UpdatedBy { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && NamePattern.IsMatch(name);

    /// <summary>Builds the reference string a destination stores instead of a raw secret.</summary>
    public static string ToReference(string name) => $"env:{name}";

    /// <summary>Returns the variable name for an <c>env:NAME</c> reference, or null if the text is not one.</summary>
    public static string? ParseReference(string? value)
    {
        if (value is null || !value.StartsWith("env:", StringComparison.Ordinal))
        {
            return null;
        }

        var name = value[4..];
        return IsValidName(name) ? name : null;
    }
}
