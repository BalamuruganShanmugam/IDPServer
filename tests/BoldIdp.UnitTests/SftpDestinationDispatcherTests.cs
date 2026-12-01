using BoldIdp.Application.Abstractions;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public class SftpDestinationDispatcherTests
{
    private sealed class NoSecret : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid t, string r, CancellationToken ct = default) => Task.FromResult("x");
    }

    [Fact]
    public void Resolves_naming_pattern()
    {
        var name = SftpDestinationDispatcher.ResolveFileName("{docType}_{id}_{date:yyyyMMdd_HHmmss}.{ext}", "Invoice", "INV-1", "CSV", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        Assert.Equal("Invoice_INV-1_20260102_030405.csv", name);
    }

    [Theory]
    [InlineData("a_b-1.json", true)]
    [InlineData("../x.json", false)]
    [InlineData("a/b.json", false)]
    [InlineData("a..b", false)]
    public void Checks_file_names(string name, bool ok) => Assert.Equal(ok, SftpDestinationDispatcher.IsSafeFileName(name));

    [Fact]
    public void Csv_neutralises_formulas()
    {
        var text = System.Text.Encoding.UTF8.GetString(SftpDestinationDispatcher.Serialize("CSV", new Dictionary<string, object?> { ["a"] = "=1+1" }));
        Assert.Contains("'=1+1", text);
    }

    [Theory]
    [InlineData("localhost", "/in")]
    [InlineData("10.0.0.5", "/in")]
    [InlineData("sftp.example.com", "relative")]
    [InlineData("sftp.example.com", "/a/../b")]
    public async Task Rejects_unsafe_targets(string host, string dir)
    {
        var sut = new SftpDestinationDispatcher(new NoSecret());
        var r = await sut.TestAsync(Guid.NewGuid(), new SftpTarget(host, 22, "Password", "u", "env:X", dir));
        Assert.False(r.Success);
    }
}
