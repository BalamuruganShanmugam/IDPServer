namespace BoldIdp.Application.Abstractions;

/// <param name="HostKey">The accepted key of the server ("SHA256:..."); any other key is refused before a password or key is sent.</param>
/// <param name="RecordFirstHostKey">Without an accepted key: true trusts the key of this connection (a saved destination's first), false refuses it.</param>
public sealed record SftpTarget(string Host, int Port, string AuthType, string Username, string SecretReference, string Directory, string? Passphrase = null, bool CreateFolderIfMissing = false,
    string? HostKey = null, bool RecordFirstHostKey = false);

/// <summary>Why a server was refused: nobody accepted its key yet, or its key is not the saved one.</summary>
public enum SftpHostKeyStatus { Unknown, Changed }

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

/// <param name="HostKey">The key the server showed, when it signed in or was refused because of its key.</param>
public sealed record SftpResult(bool Success, string Message, IReadOnlyList<string> Files, string? HostKey = null, SftpHostKeyStatus? HostKeyProblem = null);

public interface ISftpDestinationDispatcher
{
    Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default);

    /// <summary>Checks the destination folder; creates it (with parents) only when <see cref="SftpTarget.CreateFolderIfMissing"/> is set.</summary>
    Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default);

    Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default);
}
