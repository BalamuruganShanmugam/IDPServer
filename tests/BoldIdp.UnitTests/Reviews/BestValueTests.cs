using BoldIdp.Application.Exports;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>REQ-1 (FR-7D.7): a single-value field keeps one best value; the other candidates never show, count, block or export.</summary>
public sealed class BestValueTests
{
    private static FieldDefinition Leaf(string name, int order, FieldDataType type = FieldDataType.String, bool required = false, bool multiple = false) =>
        new(name, type, required, null, null, null, order, multipleItems: multiple);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1, required: true),
        Leaf("InvoiceDate", 2, FieldDataType.Date),
        Leaf("PoNumbers", 3, multiple: true),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, null, null, 4, children: [Leaf("Amount", 1, FieldDataType.Currency)]),
    ]);

    // The system Invoice package: InvoiceNumber is a required single-value field there too.
    private static SchemaPackage Package() => new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

    private static DocumentExtractionField F(string name, string value, decimal confidence, int page = 1) =>
        new() { FieldName = name, FieldValue = value, Confidence = confidence, PageNumber = page, ValidationStatus = nameof(FieldValidationStatus.Validated) };

    [Fact]
    public void The_Highest_Confidence_Value_Wins()
    {
        var fields = new[] { F("Invoice Number", "INV-1", 0.6m), F("Invoice Number", "INV-2", 0.95m) };
        Assert.Equal(fields[0].Id, Assert.Single(BestValue.LosingIds(fields, Schema)));
    }

    [Fact]
    public void A_Value_That_Parses_As_The_Field_Type_Beats_A_More_Confident_One()
    {
        var fields = new[] { F("Invoice Date", "abc", 0.95m), F("Invoice Date", "2026-01-05", 0.7m) };
        Assert.Equal(fields[0].Id, Assert.Single(BestValue.LosingIds(fields, Schema)));
    }

    [Fact]
    public void A_Non_Empty_Value_Beats_An_Empty_One_And_Ties_Go_To_The_Earlier_Value()
    {
        var empty = new[] { F("Invoice Number", "", 0.99m), F("Invoice Number", "INV-1", 0.5m) };
        Assert.Equal(empty[0].Id, Assert.Single(BestValue.LosingIds(empty, Schema)));
        var tie = new[] { F("Invoice Number", "B", 0.8m, page: 2), F("Invoice Number", "A", 0.8m, page: 1) };
        Assert.Equal(tie[0].Id, Assert.Single(BestValue.LosingIds(tie, Schema)));
    }

    [Fact]
    public void Multiple_Items_And_Table_Rows_Are_Never_Candidates()
    {
        var fields = new[] { F("PoNumbers", "PO-1", 0.5m), F("PoNumbers", "PO-2", 0.9m), F("Amount", "3", 0.5m), F("Amount", "7", 0.9m) };
        Assert.Empty(BestValue.LosingIds(fields, Schema));
    }

    [Fact]
    public void Candidates_Are_Out_Of_Scope_And_Do_Not_Block_Approval()
    {
        var best = F("Invoice Number", "INV-2", 0.95m);
        var candidate = F("Invoice Number", "INV-1", 0.4m);
        candidate.ValidationStatus = nameof(FieldValidationStatus.NeedsReview);
        var review = InReview(candidate, best);
        var scope = ReviewScope.Resolve(Package(), review.GetEffectiveFields(), review.OriginalFields)!;
        Assert.DoesNotContain(review.OriginalFields[0].Id, scope.Visible);
        Assert.Contains(review.OriginalFields[1].Id, scope.Visible);
        // Other required fields of the system package are missing here; the candidate itself never blocks.
        Assert.DoesNotContain(review.GetApprovalBlockers([], scope), b => b.FieldName == "Invoice Number");
    }

    [Fact]
    public void Rules_And_Export_Use_Only_The_Best_Value()
    {
        var rule = new ValidationRuleDefinition("r1", "pattern", null, "InvoiceNumber", ValidationRuleType.Pattern,
            new Dictionary<string, System.Text.Json.JsonElement> { ["pattern"] = System.Text.Json.JsonSerializer.SerializeToElement("^INV-2$") }, null);
        var inputs = new[] { new ValidationFieldInput("Invoice Number", "INV-1", 0.4m), new ValidationFieldInput("Invoice Number", "INV-2", 0.95m) };
        Assert.Empty(ValidationRuleEngine.Evaluate([rule], inputs, Schema));

        var fields = new[] { F("Invoice Number", "INV-1", 0.4m), F("Invoice Number", "INV-2", 0.95m) };
        var losers = BestValue.LosingIds(fields, Schema);
        var payload = StructuredPayload.Build(Schema, fields.Where(f => !losers.Contains(f.Id)).ToList());
        Assert.Equal("INV-2", payload["InvoiceNumber"]!.GetValue<string>());
    }
}
