using System.Text.Json;
using BoldIdp.Application.Extraction;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class LayoutExtractorPageSizeTests
{
    private static LocationMetadata? Location(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var field = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "test").Single();
        return field.LocationMetadata is null ? null : JsonSerializer.Deserialize<LocationMetadata>(field.LocationMetadata, JsonSerializerOptions.Web);
    }

    [Fact]
    public void Location_Carries_The_Page_Size_Reported_By_The_Extractor()
    {
        var loc = Location("{\"Pages\":[{\"PageNumber\":2,\"Width\":2100.0,\"Height\":2550.0,\"PageObjects\":[{\"Type\":\"Text\",\"Bounds\":[10,20,300,40],\"Content\":{\"Text\":\"Invoice Number: INV-1\"}}]}]}");

        Assert.NotNull(loc);
        Assert.Equal(2, loc!.PageNumber);
        Assert.Equal((10m, 20m, 300m, 40m), (loc.X, loc.Y, loc.Width, loc.Height));
        Assert.Equal((2100m, 2550m), (loc.PageWidth, loc.PageHeight));
    }

    [Fact]
    public void Location_Without_Page_Size_Serializes_Exactly_As_Before()
    {
        using var doc = JsonDocument.Parse("{\"Pages\":[{\"PageNumber\":1,\"PageObjects\":[{\"Type\":\"Text\",\"Bounds\":[1,2,3,4],\"Content\":{\"Text\":\"Invoice Number: INV-1\"}}]}]}");
        var field = new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "test").Single();

        Assert.DoesNotContain("pageWidth", field.LocationMetadata, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PageHeight", field.LocationMetadata, StringComparison.OrdinalIgnoreCase);
    }
}
