namespace BoldIdp.Application.Abstractions;

public sealed record SftpTarget(string Host, int Port, string AuthType, string Username, string SecretReference, string Directory, string? Passphrase = null, bool CreateFolderIfMissing = false);

public enum SftpFolderStatus { Exists, Created, Missing, Failed }

public sealed record SftpFolderResult(SftpFolderStatus Status, string Message);

public sealed record SftpDeliveryRequest(
    SftpTarget Target,
    string Format,
    string NamingPattern,
    string DocType,
    string DocumentId,
    bool IncludeOriginalPdf,
    IReadOnlyDictionary<string, object?> Payload,
    byte[]? OriginalPdf);

public sealed record SftpResult(bool Success, string Message, IReadOnlyList<string> Files);

public interface ISftpDestinationDispatcher
{
    Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default);

    /// <summary>Checks the destination folder; creates it (with parents) only when <see cref="SftpTarget.CreateFolderIfMissing"/> is set.</summary>
    Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default);

    Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default);
}
