using BoldIdp.Application.MappingProfiles;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>The document view shows only the fields the review shows; with no review it shows none.</summary>
public sealed class DocumentViewScopeTests
{
    private static (DocumentContext Document, DocumentExtraction Extraction, DocumentExtractionField Shown, DocumentExtractionField Hidden) Build()
    {
        var shown = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "InvoiceNumber", FieldValue = "INV-1", Confidence = 0.9m };
        var hidden = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "VendorFax", FieldValue = "123", Confidence = 0.9m };
        var document = new DocumentContext { Id = Guid.NewGuid() };
        var extraction = new DocumentExtraction(document.Id, "Invoice", "engine", "1", 0.9m, DateTimeOffset.UtcNow, [shown, hidden]);
        return (document, extraction, shown, hidden);
    }

    [Fact]
    public void Only_Fields_In_The_Review_Scope_Are_Shown()
    {
        var (document, extraction, shown, _) = Build();
        var dto = DocumentMappingProfile.ToExtractionDto(document, extraction, new HashSet<Guid> { shown.Id });
        Assert.Equal(["InvoiceNumber"], dto.Fields.Select(f => f.FieldName));
    }

    [Fact]
    public void Nothing_Is_Shown_Until_A_Review_Exists()
    {
        var (document, extraction, _, _) = Build();
        Assert.Empty(DocumentMappingProfile.ToExtractionDto(document, extraction, new HashSet<Guid>()).Fields);
    }

    [Fact]
    public void Without_A_Scope_Every_Field_Is_Shown()
    {
        var (document, extraction, _, _) = Build();
        Assert.Equal(2, DocumentMappingProfile.ToExtractionDto(document, extraction).Fields.Count);
    }
}
