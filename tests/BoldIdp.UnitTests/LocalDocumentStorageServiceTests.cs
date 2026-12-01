using Bold.IDP.Infrastructure.Options;
using Bold.IDP.Infrastructure.Storage.Local;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class LocalDocumentStorageServiceTests
{
    [Fact]
    public async Task SaveAsync_Should_Return_Path_And_Persist_File()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var file = CreateFile("InsuranceClaim.pdf", "application/pdf", "sample-pdf-content");

            var storagePath = await service.SaveAsync(file);

            Assert.False(string.IsNullOrWhiteSpace(storagePath));
            Assert.EndsWith(".pdf", storagePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(ToPhysicalPath(storagePath)));
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task OpenReadAsync_Should_Return_Readable_Stream()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var content = "document-content-for-open-read";
            var file = CreateFile("Viewer.pdf", "application/pdf", content);

            var storagePath = await service.SaveAsync(file);

            await using var stream = await service.OpenReadAsync(storagePath);
            using var reader = new StreamReader(stream);
            var readContent = await reader.ReadToEndAsync();

            Assert.Equal(content, readContent);
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task ExistsAsync_Should_Return_True_For_Existing_File()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var file = CreateFile("Exists.pdf", "application/pdf", "exists");

            var storagePath = await service.SaveAsync(file);

            var exists = await service.ExistsAsync(storagePath);

            Assert.True(exists);
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task ExistsAsync_Should_Return_False_For_Missing_File()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var missingPath = Path.Combine(rootPath, "2026", "10", "missing.pdf");

            var exists = await service.ExistsAsync(missingPath);

            Assert.False(exists);
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task DeleteAsync_Should_Remove_File()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var file = CreateFile("Delete.pdf", "application/pdf", "delete-me");

            var storagePath = await service.SaveAsync(file);

            await service.DeleteAsync(storagePath);

            Assert.False(File.Exists(ToPhysicalPath(storagePath)));
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task DeleteAsync_Should_Not_Throw_For_Missing_File()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var missingPath = Path.Combine(rootPath, "2026", "10", "missing.pdf");

            await service.DeleteAsync(missingPath);
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    [Fact]
    public async Task SaveAsync_Should_Create_Directories_Automatically()
    {
        var rootPath = CreateRootPath();
        try
        {
            var service = CreateService(rootPath);
            var file = CreateFile("Directories.pdf", "application/pdf", "dir-content");

            var storagePath = await service.SaveAsync(file);
            var physicalPath = ToPhysicalPath(storagePath);
            var directory = Path.GetDirectoryName(physicalPath);

            Assert.NotNull(directory);
            Assert.True(Directory.Exists(directory));
        }
        finally
        {
            DeleteRootPath(rootPath);
        }
    }

    private static LocalDocumentStorageService CreateService(string rootPath)
    {
        return new LocalDocumentStorageService(Options.Create(new StorageOptions
        {
            RootPath = rootPath
        }));
    }

    private static IFormFile CreateFile(string fileName, string contentType, string content)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "document", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static string CreateRootPath()
    {
        return Path.Combine(Path.GetTempPath(), "bold-idp-local-storage-tests", Guid.NewGuid().ToString("N"));
    }

    private static string ToPhysicalPath(string storagePath)
    {
        return Path.GetFullPath(storagePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static void DeleteRootPath(string rootPath)
    {
        if (Directory.Exists(rootPath))
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
