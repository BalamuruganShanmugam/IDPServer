using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class TestAssetFileDefinitionTests
{
    [Fact]
    public void Accepts_Valid_Base64_File()
    {
        var file = new TestAssetFileDefinition("sample.pdf", Convert.ToBase64String([1, 2, 3]), DateTimeOffset.UnixEpoch);
        Assert.Equal("sample.pdf", file.FileName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../a.pdf")]
    [InlineData("dir/a.pdf")]
    public void Rejects_Invalid_FileName(string name) =>
        Assert.Throws<ArgumentException>(() => new TestAssetFileDefinition(name, Convert.ToBase64String([1]), DateTimeOffset.UnixEpoch));

    [Fact]
    public void Rejects_Invalid_Base64() =>
        Assert.Throws<ArgumentException>(() => new TestAssetFileDefinition("sample.pdf", "%%%", DateTimeOffset.UnixEpoch));
}
