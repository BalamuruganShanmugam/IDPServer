using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>D-28: PBKDF2-HMAC-SHA256, 16-byte salt, 32-byte key. Iterations from Identity:PasswordIterations (minimum 1,000).</summary>
public sealed class Pbkdf2PasswordHasher : IUserPasswordHasher
{
    private const string Prefix = "pbkdf2-sha256";
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private readonly int _iterations;

    public Pbkdf2PasswordHasher(IOptions<IdentitySettings> settings) =>
        _iterations = Math.Max(1_000, settings.Value.PasswordIterations);

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, _iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Prefix}.{_iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string passwordHash)
    {
        if (password is null || string.IsNullOrWhiteSpace(passwordHash))
        {
            return false;
        }

        var parts = passwordHash.Split('.');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out var iterations) || iterations < 1)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
