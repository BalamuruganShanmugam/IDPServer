using BoldIdp.Contracts.Common;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SmokeTests
{
    [Fact]
    public void ApiResponse_Should_Create_Success()
    {
        var response = ApiResponse<string>.Success("ok");

        Assert.True(response.Succeeded);
        Assert.Equal("ok", response.Data);
    }
}