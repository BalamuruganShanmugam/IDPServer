using BoldIdp.Application.Abstractions;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SftpFolderValidationTests
{
    private sealed class FakeFolders(params string[] existing)
    {
        public HashSet<string> Existing { get; } = new(existing);
        public List<string> Created { get; } = new();
        public bool Deny { get; set; }

        public bool Exists(string path) => Existing.Contains(path);

        public void Create(string path)
        {
            if (Deny) throw new Renci.SshNet.Common.SftpPermissionDeniedException("denied");
            Existing.Add(path);
            Created.Add(path);
        }
    }

    [Fact]
    public void Existing_folder_is_reported_as_existing_and_nothing_is_created()
    {
        var fs = new FakeFolders("/out");
        var result = SftpDestinationDispatcher.EnsureFolder("/out", true, fs.Exists, fs.Create);
        Assert.Equal(SftpFolderStatus.Exists, result.Status);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public void Missing_folder_with_the_option_off_fails_and_creates_nothing()
    {
        var fs = new FakeFolders();
        var result = SftpDestinationDispatcher.EnsureFolder("/out/new", false, fs.Exists, fs.Create);
        Assert.Equal(SftpFolderStatus.Missing, result.Status);
        Assert.Contains("Destination folder '/out/new' does not exist", result.Message);
        Assert.Empty(fs.Created);
    }

    [Fact]
    public void Missing_folder_with_the_option_on_is_created_with_its_parents()
    {
        var fs = new FakeFolders("/");
        var result = SftpDestinationDispatcher.EnsureFolder("/out/new", true, fs.Exists, fs.Create);
        Assert.Equal(SftpFolderStatus.Created, result.Status);
        Assert.Equal(["/out", "/out/new"], fs.Created);
    }

    [Fact]
    public void Creation_denied_fails_with_the_folder_message()
    {
        var fs = new FakeFolders("/") { Deny = true };
        var result = SftpDestinationDispatcher.EnsureFolder("/out", true, fs.Exists, fs.Create);
        Assert.Equal(SftpFolderStatus.Failed, result.Status);
        Assert.Contains("does not exist and could not be created: permission denied", result.Message);
    }
}
