namespace BoldIdp.Application.Abstractions;

/// <summary>
/// Encrypts and decrypts secret values stored at rest.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedValue);
}
