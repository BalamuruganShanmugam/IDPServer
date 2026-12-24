namespace BoldIdp.Infrastructure.Integrations;

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using Renci.SshNet;

public sealed class SftpDestinationDispatcher : ISftpDestinationDispatcher
{
    private static readonly Regex Token = new(@"\{(docType|id|ext|date)(?::([^}]+))?\}", RegexOptions.Compiled);
    private static readonly Regex SafeName = new(@"^[A-Za-z0-9._\-]+$", RegexOptions.Compiled);

    private readonly ISecretResolver _secrets;

    private readonly SftpHostPolicy _hosts;

    public SftpDestinationDispatcher(ISecretResolver secrets, SftpHostPolicy hosts)
    {
        _secrets = secrets;
        _hosts = hosts;
    }

    public static string Extension(string format) => format.ToUpperInvariant() switch
    {
        "XML" => "xml",
        "CSV" => "csv",
        "EXCEL" => "xlsx",
        _ => "json",
    };

    public static string ResolveFileName(string pattern, string docType, string id, string format, DateTimeOffset now)
    {
        var resolved = Token.Replace(pattern, m => m.Groups[1].Value switch
        {
            "docType" => docType,
            "id" => id,
            "ext" => Extension(format),
            _ => now.ToString(string.IsNullOrEmpty(m.Groups[2].Value) ? "yyyyMMdd_HHmmss" : m.Groups[2].Value, CultureInfo.InvariantCulture),
        });
        return resolved;
    }

    public static bool IsSafeFileName(string name) => SafeName.IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

    public static byte[] Serialize(string format, IReadOnlyDictionary<string, object?> payload)
    {
        switch (format.ToUpperInvariant())
        {
            // FR-7D.5: the payload keeps the schema's nesting; XML nests elements and CSV flattens to indexed paths.
            case "XML":
                return Encoding.UTF8.GetBytes(BoldIdp.Application.Exports.StructuredPayload.ToXml(payload).ToString());
            case "CSV":
                return Encoding.UTF8.GetBytes(BoldIdp.Application.Exports.StructuredPayload.ToCsv(payload));
            case "EXCEL":
                // A real workbook: a Document sheet of field values and one sheet per table.
                return BoldIdp.Application.Exports.XlsxWriter.Build(BoldIdp.Application.Exports.DocumentDataExport.Sheets(payload));
            default:
                return JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = true });
        }
    }

    public async Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken ct = default)
    {
        string? hostKey = null;
        var problem = await ValidateAsync(target);
        if (problem is not null) return new SftpResult(false, problem, Array.Empty<string>());
        try
        {
            using var client = await ConnectAsync(tenantId, target, k => hostKey = k, ct);
            if (!client.Exists(target.Directory))
            {
                return new SftpResult(false, $"Destination folder '{target.Directory}' does not exist; it can be created on save if \"Create folder if it does not exist\" is enabled.", Array.Empty<string>(), hostKey);
            }
            return new SftpResult(true, $"Connected to {target.Host} and found {target.Directory}.", Array.Empty<string>(), hostKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(ex, hostKey);
        }
    }

    public static SftpFolderResult EnsureFolder(string directory, bool createIfMissing, Func<string, bool> exists, Action<string> create)
    {
        if (exists(directory)) return new SftpFolderResult(SftpFolderStatus.Exists, $"Destination folder '{directory}' exists.");
        if (!createIfMissing) return new SftpFolderResult(SftpFolderStatus.Missing, $"Destination folder '{directory}' does not exist.");
        try
        {
            var path = string.Empty;
            foreach (var part in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path += "/" + part;
                if (!exists(path)) create(path);
            }

            return new SftpFolderResult(SftpFolderStatus.Created, $"Destination folder '{directory}' was created.");
        }
        catch (Renci.SshNet.Common.SftpPermissionDeniedException)
        {
            return new SftpFolderResult(SftpFolderStatus.Failed, $"Destination folder '{directory}' does not exist and could not be created: permission denied.");
        }
        catch (Renci.SshNet.Common.SshException ex)
        {
            return new SftpFolderResult(SftpFolderStatus.Failed, $"Destination folder '{directory}' does not exist and could not be created: {ex.Message}");
        }
    }

    public async Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken ct = default)
    {
        string? hostKey = null;
        var problem = await ValidateAsync(target);
        if (problem is not null) return new SftpResult(false, problem, Array.Empty<string>());
        try
        {
            using var client = await ConnectAsync(tenantId, target, k => hostKey = k, ct);
            var folder = EnsureFolder(target.Directory, target.CreateFolderIfMissing, client.Exists, client.CreateDirectory);
            return new SftpResult(folder.Status is SftpFolderStatus.Exists or SftpFolderStatus.Created, folder.Message, Array.Empty<string>(), hostKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(ex, hostKey);
        }
    }

    public async Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken ct = default)
    {
        string? hostKey = null;
        var problem = await ValidateAsync(request.Target);
        if (problem is not null) return new SftpResult(false, problem, Array.Empty<string>());

        var now = DateTimeOffset.UtcNow;
        var dataName = ResolveFileName(request.NamingPattern, request.DocType, request.DocumentId, request.Format, now);
        if (!IsSafeFileName(dataName))
        {
            return new SftpResult(false, "The file name pattern produced an unsafe name. Use letters, digits, dot, dash and underscore only.", Array.Empty<string>());
        }

        try
        {
            using var client = await ConnectAsync(tenantId, request.Target, k => hostKey = k, ct);
            var folder = EnsureFolder(request.Target.Directory, request.Target.CreateFolderIfMissing, client.Exists, client.CreateDirectory);
            if (folder.Status is SftpFolderStatus.Missing or SftpFolderStatus.Failed)
                return new SftpResult(false, folder.Message, Array.Empty<string>(), hostKey);
            var dir = request.Target.Directory.TrimEnd('/');
            var sent = new List<string>();

            using (var data = new MemoryStream(Serialize(request.Format, request.Payload)))
            {
                UploadAtomically(client, data, $"{dir}/{dataName}");
                sent.Add(dataName);
            }

            if (request.IncludeOriginalPdf && request.OriginalPdf is { Length: > 0 })
            {
                var pdfName = Path.ChangeExtension(dataName, "pdf");
                using var pdf = new MemoryStream(request.OriginalPdf);
                UploadAtomically(client, pdf, $"{dir}/{pdfName}");
                sent.Add(pdfName);
            }

            return new SftpResult(true, $"Uploaded {sent.Count} file(s) to {request.Target.Directory}.", sent, hostKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(ex, hostKey);
        }
    }

    // Upload to <name>.tmp then rename so readers never see a partial file. Servers whose account may write but not
    // delete/rename (e.g. Azure Blob SFTP local users) deny that, so fall back to writing the final name directly.
    private static void UploadAtomically(SftpClient client, Stream content, string finalPath)
    {
        var tmpPath = $"{finalPath}.tmp";
        try
        {
            client.UploadFile(content, tmpPath, true);
            if (client.Exists(finalPath)) client.DeleteFile(finalPath);
            client.RenameFile(tmpPath, finalPath);
        }
        catch (Renci.SshNet.Common.SftpPermissionDeniedException)
        {
            try { if (client.Exists(tmpPath)) client.DeleteFile(tmpPath); } catch (Renci.SshNet.Common.SftpPermissionDeniedException) { }
            content.Position = 0;
            client.UploadFile(content, finalPath, true);
        }
    }

    private Task<string?> ValidateAsync(SftpTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Host) || string.IsNullOrWhiteSpace(target.Username))
            return Task.FromResult<string?>("Enter the SFTP host and username.");
        if (target.Port is < 1 or > 65535)
            return Task.FromResult<string?>("The SSH port must be between 1 and 65535.");
        if (!target.Directory.StartsWith('/') || target.Directory.Contains("..", StringComparison.Ordinal))
            return Task.FromResult<string?>("The remote directory must be an absolute path without '..'.");
        if (Uri.CheckHostName(target.Host) == UriHostNameType.Unknown)
            return Task.FromResult<string?>("The SFTP host is invalid.");
        return Task.FromResult<string?>(null);
    }

    /// <summary>The server was refused because of its host key.</summary>
    private sealed class HostKeyRefusedException(SftpHostKeyStatus status, string hostKey, string message) : Exception(message)
    {
        public SftpHostKeyStatus Status { get; } = status;

        public string HostKey { get; } = hostKey;
    }

    private static SftpResult Failed(Exception ex, string? hostKey) => ex is HostKeyRefusedException refused
        ? new SftpResult(false, refused.Message, Array.Empty<string>(), refused.HostKey, refused.Status)
        : new SftpResult(false, Describe(ex), Array.Empty<string>(), hostKey);

    /// <param name="signedIn">Called with the server's host key once it accepted the sign-in.</param>
    private async Task<SftpClient> ConnectAsync(Guid tenantId, SftpTarget target, Action<string> signedIn, CancellationToken ct)
    {
        // Checked before the secret is read, and the connection below goes to a checked address, never back to the name.
        var addresses = await _hosts.ResolveAsync(target.Host, target.Port, ct);
        var secret = await _secrets.ResolveSecretAsync(tenantId, target.SecretReference, ct);
        AuthenticationMethod method;
        if (target.AuthType.Equals("Password", StringComparison.OrdinalIgnoreCase))
        {
            method = new PasswordAuthenticationMethod(target.Username, secret);
        }
        else
        {
            using var key = new MemoryStream(Encoding.UTF8.GetBytes(secret));
            var keyFile = string.IsNullOrEmpty(target.Passphrase) ? new PrivateKeyFile(key) : new PrivateKeyFile(key, target.Passphrase);
            method = new PrivateKeyAuthenticationMethod(target.Username, keyFile);
        }

        for (var i = 0; ; i++)
        {
            var client = new SftpClient(new ConnectionInfo(addresses[i].ToString(), target.Port, target.Username, method) { Timeout = TimeSpan.FromSeconds(10) });
            var presented = string.Empty;
            (SftpHostKeyStatus Status, string Message)? problem = null;
            client.HostKeyReceived += (_, e) =>
            {
                presented = "SHA256:" + e.FingerPrintSHA256;
                problem = SftpHostKeys.Problem(target, presented);
                e.CanTrust = problem is null; // false closes the connection before the password or key is sent
            };
            try
            {
                client.Connect();
                signedIn(presented);
                return client;
            }
            catch (Exception) when (problem is not null)
            {
                client.Dispose();
                throw new HostKeyRefusedException(problem.Value.Status, presented, problem.Value.Message);
            }
            catch (System.Net.Sockets.SocketException) when (i + 1 < addresses.Count)
            {
                client.Dispose(); // this address does not answer; the name has another one
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        InvalidOperationException { Message: var m } when m.Contains("environment variable", StringComparison.OrdinalIgnoreCase) => m,
        SftpHostNotAllowedException => ex.Message,
        Renci.SshNet.Common.SshAuthenticationException => "The SFTP server rejected the credentials.",
        _ => $"The SFTP connection or upload failed ({ex.GetType().Name}: {ex.Message}). Check the host, port, credentials and directory.",
    };
}
