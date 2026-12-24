using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace BoldIdp.Infrastructure.SftpIntake;

/// <summary>
/// SSH.NET (Renci.SshNet, MIT) behind <see cref="ISftpConnector"/> (WP-013 T-206). Weak algorithms are never negotiated:
/// no SHA-1 host keys, no group1/group14-sha1/group-exchange-sha1 key exchange, no CBC ciphers.
/// </summary>
public sealed class SshNetSftpConnector : ISftpConnector
{
    private readonly SftpHostPolicy _hosts;

    public SshNetSftpConnector(SftpHostPolicy hosts) => _hosts = hosts;

    private static readonly string[] WeakKeyExchange = { "diffie-hellman-group1-sha1", "diffie-hellman-group14-sha1", "diffie-hellman-group-exchange-sha1" };
    private static readonly string[] WeakHostKeys = { "ssh-rsa", "ssh-rsa-cert-v01@openssh.com", "ssh-dss" };

    public async Task<ISftpSession> ConnectAsync(SftpConnectionRequest request, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<System.Net.IPAddress> addresses;
        try
        {
            addresses = await _hosts.ResolveAsync(request.Host, request.Port, cancellationToken);
        }
        catch (Exception ex) when (ex is SftpHostNotAllowedException or SocketException)
        {
            throw Map(ex, null);
        }

        for (var i = 0; ; i++)
        {
            try
            {
                return await ConnectAsync(request, addresses[i], cancellationToken);
            }
            catch (SftpConnectorException ex) when (ex.InnerException is SocketException && i + 1 < addresses.Count)
            {
                // this address does not answer; the name has another one
            }
        }
    }

    private static async Task<ISftpSession> ConnectAsync(SftpConnectionRequest request, System.Net.IPAddress address, CancellationToken cancellationToken)
    {
        PrivateKeyFile? keyFile = null;
        var methods = new List<AuthenticationMethod>();
        if (SftpIntakeRules.UsesKey(request.AuthMethod) && request.PrivateKey is not null)
        {
            try
            {
                keyFile = LoadKey(request.PrivateKey, request.Passphrase);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed. The saved private key could not be read.", null, ex);
            }

            methods.Add(new PrivateKeyAuthenticationMethod(request.Username, keyFile));
        }

        if (SftpIntakeRules.UsesPassword(request.AuthMethod) && request.Password is not null)
        {
            methods.Add(new PasswordAuthenticationMethod(request.Username, request.Password));
        }

        if (methods.Count == 0)
        {
            keyFile?.Dispose();
            throw new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed. No credentials are saved for this source.");
        }

        var info = new ConnectionInfo(address.ToString(), request.Port, request.Username, methods.ToArray()) { Timeout = request.ConnectTimeout };
        Harden(info);
        var client = new SftpClient(info) { OperationTimeout = request.OperationTimeout };

        SftpHostKey? presented = null;
        var mismatch = false;
        client.HostKeyReceived += (_, e) =>
        {
            var key = new SftpHostKey(e.HostKeyName, "SHA256:" + e.FingerPrintSHA256);
            presented = key;
            var expected = request.ExpectedFingerprint;
            if (string.IsNullOrWhiteSpace(expected))
            {
                e.CanTrust = true; // host key verification is optional (S-009F); Test connection reports it as not verified
                return;
            }

            var matches = expected.StartsWith("MD5:", StringComparison.OrdinalIgnoreCase)
                ? string.Equals(expected[4..], e.FingerPrintMD5, StringComparison.OrdinalIgnoreCase)
                : string.Equals(expected.TrimEnd('='), key.Fingerprint, StringComparison.Ordinal);
            mismatch = !matches;
            e.CanTrust = matches; // false closes the connection before any credential is sent
        };

        try
        {
            await client.ConnectAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            client.Dispose();
            keyFile?.Dispose();
            if (mismatch)
            {
                throw new SftpConnectorException(SftpErrorCode.HostKeyMismatch, "Server identity verification failed.", presented, ex);
            }

            throw Map(ex, presented);
        }
        catch
        {
            client.Dispose();
            keyFile?.Dispose();
            throw;
        }

        return new SshNetSftpSession(client, keyFile, presented ?? new SftpHostKey("unknown", "unknown"));
    }

    public SftpKeyInfo InspectKey(string privateKey, string? passphrase)
    {
        try
        {
            using var keyFile = LoadKey(privateKey, passphrase);
            var key = keyFile.Key;
            if (key is RsaKey && key.KeyLength < 2048)
            {
                throw SftpSourceValidationException.For("privateKey", "RSA keys must be at least 2048 bits. Use a stronger key or Ed25519.");
            }

            var type = key.ToString() ?? "key";
            return new SftpKeyInfo(type, $"{type}, {key.KeyLength} bits");
        }
        catch (SftpSourceValidationException)
        {
            throw;
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            throw SftpSourceValidationException.For("privateKey", "Private key is encrypted. Enter the key passphrase.");
        }
        catch (Exception ex) when (ex is SshException or CryptographicException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException)
        {
            throw SftpSourceValidationException.For("privateKey", string.IsNullOrEmpty(passphrase)
                ? "The key file is not a supported private key (OpenSSH, PEM, PKCS#8 or PuTTY; RSA, ECDSA or Ed25519)."
                : "The key could not be read. Check the passphrase and the key format.");
        }
    }

    /// <summary>Maps SSH.NET and socket failures to the S-009F error codes and messages. Never includes credentials.</summary>
    internal static SftpConnectorException Map(Exception ex, SftpHostKey? presented) => ex switch
    {
        SftpConnectorException known => known,
        SftpHostNotAllowedException => new SftpConnectorException(SftpErrorCode.HostNotAllowed, ex.Message, presented, ex),
        SshPassPhraseNullOrEmptyException => new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed. The private key needs its passphrase.", presented, ex),
        SshAuthenticationException => new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed. Check the user name and credentials.", presented, ex),
        SftpPermissionDeniedException => new SftpConnectorException(SftpErrorCode.PermissionDenied, "Permission denied.", presented, ex),
        SftpPathNotFoundException => new SftpConnectorException(SftpErrorCode.NotFound, "Not found on the server.", presented, ex),
        SshOperationTimeoutException => new SftpConnectorException(SftpErrorCode.Timeout, "Unable to reach host. The operation timed out.", presented, ex),
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData } =>
            new SftpConnectorException(SftpErrorCode.DnsFailed, "Unable to reach host. The host name could not be resolved.", presented, ex),
        SocketException { SocketErrorCode: SocketError.TimedOut } => new SftpConnectorException(SftpErrorCode.Timeout, "Unable to reach host. The connection timed out.", presented, ex),
        SocketException => new SftpConnectorException(SftpErrorCode.HostUnreachable, "Unable to reach host.", presented, ex),
        SshConnectionException => new SftpConnectorException(SftpErrorCode.HostUnreachable, "Unable to reach host. The SSH connection was closed by the server.", presented, ex),
        TimeoutException => new SftpConnectorException(SftpErrorCode.Timeout, "Unable to reach host. The operation timed out.", presented, ex),
        IOException => new SftpConnectorException(SftpErrorCode.HostUnreachable, "Unable to reach host. The connection was interrupted.", presented, ex),
        _ => new SftpConnectorException(SftpErrorCode.Unknown, "The SFTP server returned an error.", presented, ex)
    };

    private static PrivateKeyFile LoadKey(string privateKey, string? passphrase)
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey), writable: false);
        return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(stream) : new PrivateKeyFile(stream, passphrase);
    }

    private static void Harden(ConnectionInfo info)
    {
        RemoveWhere(info.KeyExchangeAlgorithms, name => WeakKeyExchange.Contains(name, StringComparer.Ordinal));
        RemoveWhere(info.HostKeyAlgorithms, name => WeakHostKeys.Contains(name, StringComparer.Ordinal));
        RemoveWhere(info.Encryptions, name => name.EndsWith("-cbc", StringComparison.Ordinal));
    }

    private static void RemoveWhere<TValue>(IDictionary<string, TValue> algorithms, Func<string, bool> weak)
    {
        foreach (var name in algorithms.Keys.Where(weak).ToArray())
        {
            algorithms.Remove(name);
        }
    }
}

/// <summary>One SSH.NET SFTP session. Every call is guarded so callers only ever see <see cref="SftpConnectorException"/>.</summary>
internal sealed class SshNetSftpSession : ISftpSession
{
    private readonly SftpClient _client;
    private readonly PrivateKeyFile? _key;

    public SshNetSftpSession(SftpClient client, PrivateKeyFile? key, SftpHostKey hostKey)
    {
        _client = client;
        _key = key;
        HostKey = hostKey;
    }

    public SftpHostKey HostKey { get; }

    public bool DirectoryExists(string path) => Guard(() => _client.Exists(path) && _client.Get(path).IsDirectory);

    public bool FileExists(string path) => Guard(() => _client.Exists(path));

    public IReadOnlyList<SftpRemoteFile> ListFiles(string root, bool recursive, int maxDepth, IReadOnlyCollection<string> excludedFolders)
    {
        var start = SftpIntakeRules.NormalizeRemotePath(root);
        var excluded = excludedFolders.Select(SftpIntakeRules.NormalizeRemotePath).ToArray();
        var results = new List<SftpRemoteFile>();

        void Walk(string folder, int depth)
        {
            foreach (var entry in _client.ListDirectory(folder))
            {
                if (entry.Name is "." or ".." || entry.IsSymbolicLink)
                {
                    continue;
                }

                var full = SftpPaths.Combine(folder, entry.Name);
                if (entry.IsDirectory)
                {
                    if (recursive && depth < maxDepth && !entry.Name.StartsWith('.') && !excluded.Any(x => SftpPaths.IsSameOrBelow(full, x)))
                    {
                        Walk(full, depth + 1);
                    }

                    continue;
                }

                if (!entry.IsRegularFile)
                {
                    continue;
                }

                var relative = full[(start == "/" ? 1 : start.Length + 1)..];
                var modified = new DateTimeOffset(DateTime.SpecifyKind(entry.LastWriteTimeUtc, DateTimeKind.Utc));
                results.Add(new SftpRemoteFile(full, relative, entry.Name, entry.Length, modified));
            }
        }

        Guard(() =>
        {
            Walk(start, 0);
            return true;
        });
        return results;
    }

    public byte[] Download(string path, long maxBytes) => Guard(() =>
    {
        var file = _client.Get(path);
        if (file.Length > maxBytes)
        {
            throw new SftpConnectorException(SftpErrorCode.FileTooLarge, "File exceeds maximum size.", HostKey);
        }

        using var buffer = new MemoryStream(checked((int)Math.Max(0, file.Length)));
        _client.DownloadFile(path, buffer);
        if (buffer.Length > maxBytes)
        {
            throw new SftpConnectorException(SftpErrorCode.FileTooLarge, "File exceeds maximum size.", HostKey);
        }

        return buffer.ToArray();
    });

    public void EnsureDirectory(string path) => Guard(() =>
    {
        var current = string.Empty;
        foreach (var segment in SftpIntakeRules.NormalizeRemotePath(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + segment;
            if (_client.Exists(current))
            {
                continue;
            }

            try
            {
                _client.CreateDirectory(current);
            }
            catch (SshException) when (_client.Exists(current))
            {
                // created at the same moment by someone else
            }
        }

        return true;
    });

    public void Rename(string fromPath, string toPath) => Guard(() =>
    {
        _client.RenameFile(fromPath, toPath);
        return true;
    });

    public void Delete(string path) => Guard(() =>
    {
        _client.DeleteFile(path);
        return true;
    });

    public void WriteSmallFile(string path, byte[] content) => Guard(() =>
    {
        using var input = new MemoryStream(content, writable: false);
        _client.UploadFile(input, path, canOverride: false);
        return true;
    });

    public void Dispose()
    {
        try
        {
            if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch (Exception)
        {
            // the server may already have closed the connection
        }

        _client.Dispose();
        _key?.Dispose();
    }

    private T Guard<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw SshNetSftpConnector.Map(ex, HostKey);
        }
    }
}
