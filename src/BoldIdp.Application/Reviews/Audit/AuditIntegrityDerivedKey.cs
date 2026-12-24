using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>
/// When no audit key is configured, derives one from <c>Integrations:SecretEncryptionKey</c> (HKDF-SHA256), so an installation needs only
/// that one key. Any <c>Audit:Integrity:Keys</c> or <c>ActiveKeyId</c> setting switches this off: configured keys are used exactly as given.
/// </summary>
public sealed class AuditIntegrityDerivedKey : IPostConfigureOptions<AuditIntegrityOptions>
{
    public const string KeyIdPrefix = "derived-";
    private const string MasterKeySetting = "Integrations:SecretEncryptionKey";

    // Changing this text changes every derived key, and entries signed before the change would no longer verify.
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("BoldIdp.Audit.Integrity.v1");

    private readonly IConfiguration _configuration;

    public AuditIntegrityDerivedKey(IConfiguration configuration) => _configuration = configuration;

    public void PostConfigure(string? name, AuditIntegrityOptions options)
    {
        if (options.Keys is { Count: > 0 } || !string.IsNullOrWhiteSpace(options.ActiveKeyId))
        {
            return;
        }

        // The encryption setting also accepts plain text. That is too weak to sign with, so it is not used here and the validator reports it.
        var master = _configuration[MasterKeySetting];
        if (string.IsNullOrWhiteSpace(master))
        {
            return;
        }

        var bytes = new byte[master.Length];
        if (!Convert.TryFromBase64String(master, bytes, out var written) || written < AuditIntegrityOptions.MinKeyBytes)
        {
            return;
        }

        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, bytes[..written], AuditIntegrityOptions.MinKeyBytes, info: Purpose);

        // The id carries a fingerprint, so an entry signed under an earlier encryption key can be told apart from one that was changed.
        var id = KeyIdPrefix + Convert.ToHexStringLower(SHA256.HashData(key)[..4]);
        options.Keys = new Dictionary<string, string> { [id] = Convert.ToBase64String(key) };
        options.ActiveKeyId = id;
    }
}
