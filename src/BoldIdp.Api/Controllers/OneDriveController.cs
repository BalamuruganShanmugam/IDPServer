using BoldIdp.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// OneDrive integration API.
/// Handles Phase 1 application-only connection tests and file fetches.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize(Policy = BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage)]
[Route("api/v1/onedrive")]
public sealed class OneDriveController : ControllerBase
{
    private readonly IOneDriveService _oneDriveService;
    private readonly ILogger<OneDriveController> _logger;

    public OneDriveController(
        IOneDriveService oneDriveService,
        ILogger<OneDriveController> logger)
    {
        _oneDriveService = oneDriveService;
        _logger = logger;
    }

    /// <summary>
    /// Test OneDrive connection.
    /// </summary>
    [HttpPost("test-connection")]
    [ProducesResponseType(typeof(ConnectionTestResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> TestConnection(
        [FromBody] OneDriveConnectionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var options = request.ToOptions();
            var result = await _oneDriveService.TestConnectionAsync(options, cancellationToken);

            return Ok(new ConnectionTestResponse
            {
                IsConnected = result.IsConnected,
                Message = result.Message,
                UserDisplayName = result.UserDisplayName,
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing OneDrive connection");
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = ex.Message });
        }
    }

    /// <summary>
    /// Fetch files from OneDrive folder.
    /// </summary>
    [HttpPost("fetch-files")]
    [ProducesResponseType(typeof(FetchFilesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> FetchFiles(
        [FromBody] FetchFilesRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var options = request.ToOptions();
            var files = await _oneDriveService.FetchFilesAsync(options, cancellationToken);

            return Ok(new FetchFilesResponse
            {
                Success = true,
                FileCount = files.Count,
                Files = files.Select(OneDriveFileInfo.FromApplicationDto).ToList(),
                Message = $"Successfully fetched {files.Count} files",
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching OneDrive files");
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = ex.Message });
        }
    }
}

/// <summary>
/// Request to test OneDrive connection.
/// </summary>
public sealed record OneDriveConnectionRequest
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

    public OneDriveConnectionOptions ToOptions() => new()
    {
        DirectoryTenantId = DirectoryTenantId,
        ClientId = ClientId,
        CredentialPath = CredentialPath,
        DriveId = DriveId,
        AccountType = AccountType,
        AuthMode = AuthMode,
        FolderPath = FolderPath,
        FolderItemId = FolderItemId,
        ExternalShare = ExternalShare,
    };
}

/// <summary>
/// Request to fetch files from OneDrive.
/// </summary>
public sealed record FetchFilesRequest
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
    public bool IncludeSubfolders { get; init; }
    public int MaxDepth { get; init; } = 5;
    public string[] FileTypes { get; init; } = Array.Empty<string>();
    public string FileNameFilter { get; init; } = "*";
    public int MaxFileSizeMb { get; init; } = 50;
    public int MaxItemsPerRun { get; init; } = 1000;

    public OneDriveFetchOptions ToOptions() => new()
    {
        DirectoryTenantId = DirectoryTenantId,
        ClientId = ClientId,
        CredentialPath = CredentialPath,
        DriveId = DriveId,
        AccountType = AccountType,
        AuthMode = AuthMode,
        FolderPath = FolderPath,
        FolderItemId = FolderItemId,
        ExternalShare = ExternalShare,
        IncludeSubfolders = IncludeSubfolders,
        MaxDepth = MaxDepth,
        FileTypes = FileTypes,
        FileNameFilter = FileNameFilter,
        MaxFileSizeMb = MaxFileSizeMb,
        MaxItemsPerRun = MaxItemsPerRun,
    };
}

/// <summary>
/// Response from connection test.
/// </summary>
public sealed record ConnectionTestResponse
{
    public bool IsConnected { get; init; }
    public string? Message { get; init; }
    public string? UserDisplayName { get; init; }
}

/// <summary>
/// Response from file fetch.
/// </summary>
public sealed record FetchFilesResponse
{
    public bool Success { get; init; }
    public int FileCount { get; init; }
    public IEnumerable<OneDriveFileInfo> Files { get; init; } = Array.Empty<OneDriveFileInfo>();
    public string? Message { get; init; }
}

/// <summary>
/// OneDrive file information for API responses.
/// </summary>
public sealed record OneDriveFileInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public long Size { get; init; }
    public string Modified { get; init; } = string.Empty;
    public string MimeType { get; init; } = string.Empty;
    public string WebUrl { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string LocalFolderId { get; init; } = string.Empty;
    public string LocalPath { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;

    public static OneDriveFileInfo FromApplicationDto(OneDriveFileDto applicationDto)
    {
        return new OneDriveFileInfo
        {
            Id = applicationDto.Id,
            Name = applicationDto.Name,
            Size = applicationDto.Size,
            Modified = applicationDto.Modified.ToString("O"),
            MimeType = applicationDto.MimeType,
            WebUrl = applicationDto.WebUrl,
            DownloadUrl = applicationDto.DownloadUrl,
            LocalFolderId = applicationDto.LocalFolderId,
            LocalPath = applicationDto.LocalPath,
            Extension = applicationDto.Extension,
        };
    }
}