using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Contracts.Documents;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ViewerCoordinatesTests
{
    private static LocationMetadata Loc(decimal x, decimal y, decimal w, decimal h, decimal? pw = null, decimal? ph = null) =>
        new() { PageNumber = 1, X = x, Y = y, Width = w, Height = h, PageWidth = pw, PageHeight = ph };

    [Fact]
    public void Images_With_Page_Sizes_Are_Normalized() =>
        Assert.Equal("normalized", ViewerCoordinates.UnitFor("image/tiff", [Loc(1, 1, 1, 1, 100, 200), null]));

    [Theory]
    [InlineData("application/pdf")]
    [InlineData(null)]
    [InlineData("application/msword")]
    public void Non_Images_Keep_Points(string? contentType) =>
        Assert.Equal("points", ViewerCoordinates.UnitFor(contentType, [Loc(1, 1, 1, 1, 100, 200)]));

    [Fact]
    public void One_Field_Without_A_Page_Size_Keeps_The_Whole_Document_In_Points() =>
        Assert.Equal("points", ViewerCoordinates.UnitFor("image/png", [Loc(1, 1, 1, 1, 100, 200), Loc(1, 1, 1, 1)]));

    [Fact]
    public void Normalize_Divides_By_The_Page_Size_And_Clamps()
    {
        var n = ViewerCoordinates.Normalize(Loc(50, 100, 3000, 20, 1000, 500));

        Assert.Equal((0.05m, 0.2m, 1m, 0.04m), (n.X, n.Y, n.Width, n.Height));
        Assert.Null(n.PageWidth);
    }
}
