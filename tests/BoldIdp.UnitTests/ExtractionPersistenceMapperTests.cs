using BoldIdp.Domain;
using BoldIdp.SharedKernel;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ExtractionPersistenceMapperTests
{
    [Fact]
    public void ToExtractionResult_Should_Preserve_Field_Metadata_And_OverallConfidence()
    {
        var extraction = new DocumentExtraction(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            "Invoice",
            ExtractionEngineNames.SyncfusionSmartDataExtraction,
            ExtractionEngineNames.SyncfusionSmartDataExtractionVersion,
            96.2m,
            DateTimeOffset.Parse("2026-10-15T12:00:00Z"),
            [
                new DocumentExtractionField
                {
                    Id = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                    ExtractionId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                    FieldName = "Invoice Number",
                    FieldValue = "INV-2026-1001",
                    Confidence = 98.5m,
                    PageNumber = 1,
                    Source = ExtractionEngineNames.SyncfusionSmartDataExtractionSource,
                    ValidationStatus = "Validated",
                    LocationMetadata = "{\"boundingBox\":{\"x\":1,\"y\":2,\"width\":3,\"height\":4}}",
                    ConfidenceSource = "Syncfusion"
                }
            ],
            "{\"native\":true}",
            "{\"native\":true}");

        var result = ExtractionPersistenceMapper.ToExtractionResult(extraction);

        Assert.Equal(extraction.DocumentId, result.DocumentId);
        Assert.Equal(ExtractionEngineNames.SyncfusionSmartDataExtraction, result.ProviderName);
        Assert.Equal(96.2m, result.OverallConfidence);
        Assert.Equal(DateTimeOffset.Parse("2026-10-15T12:00:00Z"), result.ProcessedAtUtc);
        Assert.Single(result.DetailedFields);

        var field = Assert.Single(result.DetailedFields);
        Assert.Equal("Invoice Number", field.Name);
        Assert.Equal("INV-2026-1001", field.Value);
        Assert.Equal(0.985m, field.Confidence);
        Assert.Equal("{\"boundingBox\":{\"x\":1,\"y\":2,\"width\":3,\"height\":4}}", field.LocationMetadata);
        Assert.Equal("Syncfusion", field.ConfidenceSource);
    }
}