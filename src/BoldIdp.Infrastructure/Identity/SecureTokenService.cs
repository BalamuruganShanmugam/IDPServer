using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class SecureTokenService : ISecureTokenService
{
    public SecureToken Create()
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return new SecureToken(token, Hash(token));
    }

    public string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty))).ToLowerInvariant();
}
