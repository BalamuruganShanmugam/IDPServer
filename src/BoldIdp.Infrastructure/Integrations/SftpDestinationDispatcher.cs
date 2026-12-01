namespace BoldIdp.Infrastructure.Integrations;

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using Renci.SshNet;

public sealed class SftpDestinationDispatcher : ISftpDestinationDispatcher
{
    private static readonly Regex Token = new(@"\{(docType|id|ext|date)(?::([^}]+))?\}", RegexOptions.Compiled);
    private static readonly Regex SafeName = new(@"^[A-Za-z0-9._\-]+$", RegexOptions.Compiled);

    private readonly ISecretResolver _secrets;

    public SftpDestinationDispatcher(ISecretResolver secrets) => _secrets = secrets;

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
            case "XML":
                var xml = new System.Xml.Linq.XElement("Document", payload.Select(p =>
                    new System.Xml.Linq.XElement(System.Xml.XmlConvert.EncodeLocalName(p.Key), p.Value?.ToString() ?? string.Empty)));
                return Encoding.UTF8.GetBytes(xml.ToString());
            case "CSV":
            case "EXCEL":
                var header = string.Join(",", payload.Keys.Select(Csv));
                var row = string.Join(",", payload.Values.Select(v => Csv(v?.ToString() ?? string.Empty)));
                return Encoding.UTF8.GetBytes(header + "\n" + row + "\n");
            default:
                return JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = true });
        }
    }

    // Prefix formula characters so spreadsheet apps do not run values as formulas.
    private static string Csv(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return value.Contains(',') || value.Contains('"') || value.Contains('\n') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    public async Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken ct = default)
    {
        var problem = await ValidateAsync(target);
        if (problem is not null) return new SftpResult(false, problem, Array.Empty<string>());
        try
        {
            using var client = await ConnectAsync(tenantId, target, ct);
            if (!client.Exists(target.Directory))
            {
                return new SftpResult(false, $"Remote directory '{target.Directory}' was not found.", Array.Empty<string>());
            }
            return new SftpResult(true, $"Connected to {target.Host} and found {target.Directory}.", Array.Empty<string>());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SftpResult(false, Describe(ex), Array.Empty<string>());
        }
    }

    public async Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken ct = default)
    {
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
            using var client = await ConnectAsync(tenantId, request.Target, ct);
            var dir = request.Target.Directory.TrimEnd('/');
            var sent = new List<string>();

            using (var data = new MemoryStream(Serialize(request.Format, request.Payload)))
            {
                client.UploadFile(data, $"{dir}/{dataName}", true);
                sent.Add(dataName);
            }

            if (request.IncludeOriginalPdf && request.OriginalPdf is { Length: > 0 })
            {
                var pdfName = Path.ChangeExtension(dataName, "pdf");
                using var pdf = new MemoryStream(request.OriginalPdf);
                client.UploadFile(pdf, $"{dir}/{pdfName}", true);
                sent.Add(pdfName);
            }

            return new SftpResult(true, $"Uploaded {sent.Count} file(s) to {request.Target.Directory}.", sent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SftpResult(false, Describe(ex), Array.Empty<string>());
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
        if (Uri.CheckHostName(target.Host) == UriHostNameType.Unknown ||
            RestDestinationDispatcher.IsBlockedHost(new Uri($"sftp://{target.Host}")))
            return Task.FromResult<string?>("The SFTP host is invalid, or is a loopback or private address.");
        return Task.FromResult<string?>(null);
    }

    private async Task<SftpClient> ConnectAsync(Guid tenantId, SftpTarget target, CancellationToken ct)
    {
        var secret = await _secrets.ResolveSecretAsync(tenantId, target.SecretReference, ct);
        AuthenticationMethod method;
        if (target.AuthType.Equals("Password", StringComparison.OrdinalIgnoreCase))
        {
            method = new PasswordAuthenticationMethod(target.Username, secret);
        }
        else
        {
            using var key = new MemoryStream(Encoding.UTF8.GetBytes(secret));
            method = new PrivateKeyAuthenticationMethod(target.Username, new PrivateKeyFile(key));
        }

        var client = new SftpClient(new ConnectionInfo(target.Host, target.Port, target.Username, method) { Timeout = TimeSpan.FromSeconds(10) });
        try
        {
            client.Connect();
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        InvalidOperationException { Message: var m } when m.Contains("environment variable", StringComparison.OrdinalIgnoreCase) => m,
        Renci.SshNet.Common.SshAuthenticationException => "The SFTP server rejected the credentials.",
        _ => "The SFTP connection or upload failed. Check the host, port, credentials and directory.",
    };
}
