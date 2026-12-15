using Azure.Identity;
using BoldIdp.Application.Abstractions;
using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BoldIdp.Infrastructure;

/// <summary>
/// Microsoft Graph-backed OneDrive connector.
/// </summary>
public sealed class OneDriveService : IOneDriveService
{
    private readonly ILogger<OneDriveService> _logger;
    private readonly string _importRoot;

    public OneDriveService(ILogger<OneDriveService> logger)
    {
        _logger = logger;
        _importRoot = Path.Combine(AppContext.BaseDirectory, "onedrive-imports");
    }

    public async Task<OneDriveConnectionResult> TestConnectionAsync(
        OneDriveConnectionOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);

        var client = CreateGraphClient(options);
        var folder = await ResolveFolderAsync(client, options, cancellationToken);

        return new OneDriveConnectionResult
        {
            IsConnected = true,
            Message = "Connection successful",
            UserDisplayName = folder?.Name ?? options.DriveId,
        };
    }

    public async Task<IReadOnlyList<OneDriveFileDto>> FetchFilesAsync(
        OneDriveFetchOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);

        var client = CreateGraphClient(options);
        var folder = await ResolveFolderAsync(client, options, cancellationToken);
        if (folder is null || string.IsNullOrWhiteSpace(folder.Id))
        {
            return Array.Empty<OneDriveFileDto>();
        }

        var folderId = Guid.NewGuid().ToString("N");
        var destination = Path.Combine(_importRoot, folderId);
        Directory.CreateDirectory(destination);

        _logger.LogInformation(
            "Fetching OneDrive files from drive {DriveId} into {Destination}",
            options.DriveId,
            destination);

        var savedFiles = new List<OneDriveFileDto>();
        await CollectFilesAsync(
            client,
            options,
            folder.Id,
            folderId,
            destination,
            savedFiles,
            depth: 0,
            cancellationToken);

        return savedFiles;
    }

    private async Task CollectFilesAsync(
        GraphServiceClient client,
        OneDriveFetchOptions options,
        string folderItemId,
        string folderId,
        string destination,
        IList<OneDriveFileDto> savedFiles,
        int depth,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (savedFiles.Count >= options.MaxItemsPerRun)
        {
            return;
        }

        var children = await client.Drives[options.DriveId].Items[folderItemId].Children.GetAsync(cancellationToken: cancellationToken);
        var items = children?.Value ?? [];

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (savedFiles.Count >= options.MaxItemsPerRun)
            {
                return;
            }

            if (item.Folder is not null)
            {
                if (options.IncludeSubfolders && depth < options.MaxDepth)
                {
                    await CollectFilesAsync(
                        client,
                        options,
                        item.Id ?? string.Empty,
                        folderId,
                        destination,
                        savedFiles,
                        depth + 1,
                        cancellationToken);
                }

                continue;
            }

            if (item.File is null || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Id))
            {
                continue;
            }

            if (!ShouldInclude(item, options))
            {
                continue;
            }

            savedFiles.Add(await SaveItemAsync(client, options, item, folderId, destination, cancellationToken));
        }
    }

    private async Task<OneDriveFileDto> SaveItemAsync(
        GraphServiceClient client,
        OneDriveFetchOptions options,
        DriveItem item,
        string folderId,
        string destination,
        CancellationToken cancellationToken)
    {
        var safeName = Path.GetFileName(item.Name!);
        var localFile = Path.Combine(destination, safeName);
        var downloadUrl = item.AdditionalData != null && item.AdditionalData.TryGetValue("@microsoft.graph.downloadUrl", out var downloadUrlValue)
            ? downloadUrlValue?.ToString() ?? string.Empty
            : string.Empty;
        var webUrl = item.WebUrl ?? string.Empty;
        var modified = item.LastModifiedDateTime?.UtcDateTime ?? DateTime.UtcNow;
        var extension = Path.GetExtension(safeName).ToLowerInvariant();

        try
        {
            await using var sourceStream = await client.Drives[options.DriveId].Items[item.Id!].Content.GetAsync(cancellationToken: cancellationToken);
            await using var targetStream = File.Create(localFile);
            await sourceStream!.CopyToAsync(targetStream, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not download {FileName}; saving the reference URL instead.", safeName);
            await File.WriteAllTextAsync(localFile + ".url", webUrl, cancellationToken);
        }

        return new OneDriveFileDto
        {
            Id = item.Id ?? Guid.NewGuid().ToString("N"),
            Name = safeName,
            Size = item.Size ?? 0,
            Modified = modified,
            MimeType = item.File?.MimeType ?? GetMimeType(extension),
            WebUrl = webUrl,
            DownloadUrl = downloadUrl,
            LocalFolderId = folderId,
            LocalPath = Path.Combine("onedrive-imports", folderId, safeName),
            Extension = extension,
        };
    }

    private async Task<DriveItem?> ResolveFolderAsync(
        GraphServiceClient client,
        OneDriveConnectionOptions options,
        CancellationToken cancellationToken)
    {
        if (options.ExternalShare)
        {
            if (string.IsNullOrWhiteSpace(options.FolderItemId))
            {
                throw new InvalidOperationException("folderItemId is required when externalShare is true.");
            }

            return await client.Drives[options.DriveId].Items[options.FolderItemId].GetAsync(cancellationToken: cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(options.FolderPath))
        {
            var relativePath = options.FolderPath.Trim().TrimStart('/');
            if (relativePath.Length == 0)
            {
                return await client.Drives[options.DriveId].Root.GetAsync(cancellationToken: cancellationToken);
            }

            return await client.Drives[options.DriveId].Root.ItemWithPath(relativePath).GetAsync(cancellationToken: cancellationToken);
        }

        return await client.Drives[options.DriveId].Root.GetAsync(cancellationToken: cancellationToken);
    }

    private static GraphServiceClient CreateGraphClient(OneDriveConnectionOptions options)
    {
        var secret = ResolveSecret(options.CredentialPath);
        var credential = new ClientSecretCredential(options.DirectoryTenantId, options.ClientId, secret);
        return new GraphServiceClient(credential, ["https://graph.microsoft.com/.default"]);
    }

    private static void ValidateOptions(OneDriveConnectionOptions options)
    {
        if (!string.Equals(options.AccountType, "Business", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("accountType=Personal is not available in Phase 1.");
        }

        if (!string.Equals(options.AuthMode, "Application", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("authMode=Delegated is not available in Phase 1.");
        }
    }

    private static string ResolveSecret(string credentialPath)
    {
        if (string.IsNullOrWhiteSpace(credentialPath))
        {
            throw new InvalidOperationException("Credential path is required.");
        }

        if (credentialPath.StartsWith("vault://", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Secret store references are not configured in this environment.");
        }

        var secret = Environment.GetEnvironmentVariable(credentialPath);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException($"Environment variable '{credentialPath}' is not set.");
        }

        return secret;
    }

    private static bool ShouldInclude(DriveItem item, OneDriveFetchOptions options)
    {
        var extension = Path.GetExtension(item.Name ?? string.Empty).TrimStart('.').ToLowerInvariant();
        if (options.FileTypes.Count > 0 && !options.FileTypes.Any(fileType => string.Equals(fileType, extension, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (item.Size is long size && options.MaxFileSizeMb > 0)
        {
            var maxBytes = options.MaxFileSizeMb * 1024L * 1024L;
            if (size > maxBytes)
            {
                return false;
            }
        }

        return GlobMatch(item.Name ?? string.Empty, options.FileNameFilter);
    }

    private static bool GlobMatch(string input, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern == "*")
        {
            return true;
        }

        var text = input.ToLowerInvariant();
        var wildcard = pattern.ToLowerInvariant();
        var textIndex = 0;
        var patternIndex = 0;
        var starIndex = -1;
        var matchIndex = 0;

        while (textIndex < text.Length)
        {
            if (patternIndex < wildcard.Length && (wildcard[patternIndex] == '?' || wildcard[patternIndex] == text[textIndex]))
            {
                textIndex++;
                patternIndex++;
                continue;
            }

            if (patternIndex < wildcard.Length && wildcard[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                matchIndex = textIndex;
                continue;
            }

            if (starIndex != -1)
            {
                patternIndex = starIndex + 1;
                textIndex = ++matchIndex;
                continue;
            }

            return false;
        }

        while (patternIndex < wildcard.Length && wildcard[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == wildcard.Length;
    }

    private static string GetMimeType(string extension)
    {
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".doc" => "application/msword",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xls" => "application/vnd.ms-excel",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".txt" => "text/plain",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            _ => "application/octet-stream",
        };
    }
}