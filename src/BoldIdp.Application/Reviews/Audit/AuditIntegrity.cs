using System.Security.Cryptography;
using System.Text;
using BoldIdp.Domain.Reviews;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>
/// HMAC integrity configuration (S-004R §8.4). Keys come from configuration / environment only
/// (<c>Audit__Integrity__Keys__{keyId}</c>, base64, at least 32 bytes) or, when none is set, from <see cref="AuditIntegrityDerivedKey"/>;
/// there is no built-in key.
/// </summary>
public sealed class AuditIntegrityOptions
{
    public const string SectionName = "Audit:Integrity";
    public const int MinKeyBytes = 32;
    internal const string NoKeyMessage = "No audit integrity key is available. Set Integrations:SecretEncryptionKey to a base64-encoded key of at least 32 bytes, or set Audit:Integrity:Keys and Audit:Integrity:ActiveKeyId.";

    /// <summary>Key identifier used for new signatures.</summary>
    public string? ActiveKeyId { get; set; }

    /// <summary>All verification keys (keyId to base64 key). Retired keys stay here so older entries still verify.</summary>
    public Dictionary<string, string> Keys { get; set; } = new();

    /// <summary>Development/test only: generate a random in-process key when none is configured. Must stay false in production.</summary>
    public bool AllowEphemeralKey { get; set; }
}

/// <summary>Fail-fast startup validation of <see cref="AuditIntegrityOptions"/> (missing, empty, malformed or weak keys; unknown active key).</summary>
public sealed class AuditIntegrityOptionsValidator : IValidateOptions<AuditIntegrityOptions>
{
    public ValidateOptionsResult Validate(string? name, AuditIntegrityOptions options)
    {
        var errors = new List<string>();
        var keys = options.Keys ?? new Dictionary<string, string>();
        if (keys.Count == 0)
        {
            if (!options.AllowEphemeralKey)
            {
                errors.Add(AuditIntegrityOptions.NoKeyMessage);
            }

            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }

        foreach (var (id, value) in keys)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                errors.Add("Audit integrity key id must not be empty.");
            }
            else if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add($"Audit integrity key '{id}' is empty.");
            }
            else
            {
                var buffer = new byte[value.Length];
                if (!Convert.TryFromBase64String(value, buffer, out var written))
                {
                    errors.Add($"Audit integrity key '{id}' is not valid base64.");
                }
                else if (written < AuditIntegrityOptions.MinKeyBytes)
                {
                    errors.Add($"Audit integrity key '{id}' must be at least {AuditIntegrityOptions.MinKeyBytes} bytes.");
                }
            }
        }

        if (string.IsNullOrWhiteSpace(options.ActiveKeyId) || !keys.ContainsKey(options.ActiveKeyId))
        {
            errors.Add("Audit:Integrity:ActiveKeyId does not reference a configured key.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

public interface IAuditIntegrityService
{
    /// <summary>
    /// Returns the entry carrying a signature and key id. Its time is cut to microseconds, which every database can store; the rest of
    /// the payload is untouched.
    /// </summary>
    ReviewAudit Sign(ReviewAudit entry);

    /// <summary>True only when the entry has a signature, its key is known, and the recomputed HMAC matches.</summary>
    bool Verify(ReviewAudit entry);
}

public sealed class AuditIntegrityException : BoldIdp.SharedKernel.BoldIdpException
{
    public AuditIntegrityException(IReadOnlyList<Guid> failedEntryIds)
        : base($"Audit integrity validation failed for {failedEntryIds.Count} entr{(failedEntryIds.Count == 1 ? "y" : "ies")}.") => FailedEntryIds = failedEntryIds;

    public IReadOnlyList<Guid> FailedEntryIds { get; }
}

public sealed class AuditIntegrityService : IAuditIntegrityService
{
    private const string Version = "v2";
    private readonly string _activeKeyId;
    private readonly Dictionary<string, byte[]> _keys;

    public AuditIntegrityService(IOptions<AuditIntegrityOptions> options)
    {
        var o = options.Value;
        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, value) in o.Keys)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(value);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException($"Audit integrity key '{id}' is not valid base64.");
            }

            if (bytes.Length < AuditIntegrityOptions.MinKeyBytes)
            {
                throw new InvalidOperationException($"Audit integrity key '{id}' must be at least {AuditIntegrityOptions.MinKeyBytes} bytes.");
            }

            _keys[id] = bytes;
        }

        if (_keys.Count == 0)
        {
            if (!o.AllowEphemeralKey)
            {
                throw new InvalidOperationException(AuditIntegrityOptions.NoKeyMessage);
            }

            _keys["ephemeral"] = RandomNumberGenerator.GetBytes(AuditIntegrityOptions.MinKeyBytes);
            _activeKeyId = "ephemeral";
            return;
        }

        _activeKeyId = o.ActiveKeyId ?? string.Empty;
        if (!_keys.ContainsKey(_activeKeyId))
        {
            throw new InvalidOperationException("Audit:Integrity:ActiveKeyId does not reference a configured key.");
        }
    }

    public ReviewAudit Sign(ReviewAudit entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // PostgreSQL stores microseconds only: a finer time would come back changed and the signature would no longer match.
        entry = entry with { OccurredAt = entry.OccurredAt.AddTicks(-(entry.OccurredAt.Ticks % TimeSpan.TicksPerMicrosecond)) };
        return entry with { Signature = Compute(entry, _keys[_activeKeyId]), SignatureKeyId = _activeKeyId };
    }

    public bool Verify(ReviewAudit entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrEmpty(entry.Signature) || string.IsNullOrEmpty(entry.SignatureKeyId) || !_keys.TryGetValue(entry.SignatureKeyId, out var key))
        {
            return false;
        }

        try
        {
            var actual = Convert.FromBase64String(entry.Signature);
            if (Matches(entry, key, actual))
            {
                return true;
            }

            // Older entries were signed with the full time, and PostgreSQL dropped its last decimal: one of the nine others must match.
            return entry.OccurredAt.Ticks % TimeSpan.TicksPerMicrosecond == 0
                && Enumerable.Range(1, (int)TimeSpan.TicksPerMicrosecond - 1)
                    .Any(lost => Matches(entry with { OccurredAt = entry.OccurredAt.AddTicks(lost) }, key, actual));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool Matches(ReviewAudit entry, byte[] key, byte[] signature) =>
        CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(Compute(entry, key)), signature);

    // Length-prefixed canonical form: unambiguous, independent of dictionary order. Sequence is store-assigned and not signed.
    private static string Compute(ReviewAudit e, byte[] key)
    {
        var sb = new StringBuilder();
        void Add(string? v) => sb.Append(v?.Length ?? -1).Append(':').Append(v).Append('|');
        Add(Version);
        Add(e.Id.ToString("D"));
        Add(e.ReviewId.ToString("D"));
        Add(e.TenantId.ToString("D"));
        Add(e.EventType);
        Add(e.UserId?.ToString("D"));
        Add(e.FieldId?.ToString("D"));
        Add(e.OccurredAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        foreach (var kv in (e.Metadata ?? new Dictionary<string, string>()).OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            Add(kv.Key);
            Add(kv.Value);
        }

        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
