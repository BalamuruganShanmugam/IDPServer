namespace BoldIdp.Application.Abstractions;

/// <summary>
/// OneDrive connector configuration used by the application-only Phase 1 flow.
/// </summary>
public record OneDriveConnectionOptions
{
    public required string DirectoryTenantId { get; init; }
    public required string ClientId { get; init; }
    public required string CredentialPath { get; init; }
    public required string DriveId { get; init; }
    public string AccountType { get; init; } = "Business";
    public string AuthMode { get; init; } = "Application";
    public string? FolderPath { get; init; }
    public string? FolderItemId { get; init; }
    public bool ExternalShare { get; init; }
}

/// <summary>
/// OneDrive fetch options extend the connection options with Phase 1 sync settings.
/// </summary>
public sealed record OneDriveFetchOptions : OneDriveConnectionOptions
{
    public bool IncludeSubfolders { get; init; }
    public int MaxDepth { get; init; } = 5;
    public IReadOnlyCollection<string> FileTypes { get; init; } = Array.Empty<string>();
    public string FileNameFilter { get; init; } = "*";
    public int MaxFileSizeMb { get; init; } = 50;
    public int MaxItemsPerRun { get; init; } = 1000;
}

/// <summary>
/// OneDrive file fetching service.
/// Uses Microsoft Graph application permissions to fetch files from OneDrive.
/// </summary>
public interface IOneDriveService
{
    /// <summary>
    /// Test OneDrive connection using app-only credentials and the configured drive or folder.
    /// </summary>
    Task<OneDriveConnectionResult> TestConnectionAsync(
        OneDriveConnectionOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetch files from OneDrive using Microsoft Graph and persist downloaded copies locally.
    /// </summary>
    Task<IReadOnlyList<OneDriveFileDto>> FetchFilesAsync(
        OneDriveFetchOptions options,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// OneDrive file DTO.
/// </summary>
public class OneDriveFileDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public string MimeType { get; set; } = string.Empty;
    public string WebUrl { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string LocalFolderId { get; set; } = string.Empty;
    public string LocalPath { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
}

/// <summary>
/// Connection test result.
/// </summary>
public class OneDriveConnectionResult
{
    public bool IsConnected { get; set; }
    public string? Message { get; set; }
    public string? UserDisplayName { get; set; }
}