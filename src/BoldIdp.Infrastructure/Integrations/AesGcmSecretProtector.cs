using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Abstractions;

namespace BoldIdp.Infrastructure.Integrations;

/// <summary>
/// AES-256-GCM secret protector. Output is base64 of nonce (12) + tag (16) + ciphertext.
/// </summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private readonly byte[] _key;

    public AesGcmSecretProtector(byte[] key)
    {
        if (key is null || key.Length != KeySize)
        {
            throw new ArgumentException("The encryption key must be 32 bytes (256 bits).", nameof(key));
        }

        _key = (byte[])key.Clone();
    }

    /// <summary>Creates a protector from a base64-encoded 32-byte key.</summary>
    public static AesGcmSecretProtector FromBase64Key(string base64Key)
    {
        try
        {
            return new AesGcmSecretProtector(Convert.FromBase64String(base64Key));
        }
        catch (FormatException)
        {
            throw new ArgumentException("The encryption key must be valid base64.", nameof(base64Key));
        }
    }

    /// <summary>
    /// Creates a protector from configuration (Integrations:SecretEncryptionKey or Security:EncryptionKey). Without a key, a fixed
    /// development key is used only when <paramref name="allowDevelopmentKey"/> is true (local development); otherwise this throws,
    /// because that key is public and would let anyone with the database decrypt every stored secret.
    /// </summary>
    public static AesGcmSecretProtector Create(Microsoft.Extensions.Configuration.IConfiguration configuration, bool allowDevelopmentKey = true)
    {
        var keyStr = configuration["Integrations:SecretEncryptionKey"]
            ?? configuration["Security:EncryptionKey"];
        if (!string.IsNullOrWhiteSpace(keyStr))
        {
            if (keyStr.Length == 44 && Convert.TryFromBase64String(keyStr, new byte[32], out _))
            {
                return FromBase64Key(keyStr);
            }
            using var sha = SHA256.Create();
            return new AesGcmSecretProtector(sha.ComputeHash(Encoding.UTF8.GetBytes(keyStr)));
        }

        if (!allowDevelopmentKey)
        {
            throw new InvalidOperationException(
                "Integrations:SecretEncryptionKey is not set. Set it to a base64-encoded 32-byte key before storing integration secrets outside development.");
        }

        var devSeed = "BoldIdp.DefaultIntegrationsKey.DevMode";
        using var devSha = SHA256.Create();
        return new AesGcmSecretProtector(devSha.ComputeHash(Encoding.UTF8.GetBytes(devSeed)));
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var plain = Encoding.UTF8.GetBytes(plaintext);
        var payload = new byte[NonceSize + TagSize + plain.Length];
        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);

        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string protectedValue)
    {
        ArgumentNullException.ThrowIfNull(protectedValue);

        var payload = Convert.FromBase64String(protectedValue);
        if (payload.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("The protected value is malformed.");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);

        return Encoding.UTF8.GetString(plain);
    }
}
