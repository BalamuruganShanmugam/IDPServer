using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Contracts.Documents;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>FR-7D.3: review covers the schema's fields, as ABBYY, Azure, AWS and Google do; the rest neither shows nor blocks approval.</summary>
public sealed class ReviewScopeTests
{
    private static readonly string[] NoRequired = Array.Empty<string>();

    // The system Invoice package: InvoiceNumber is required, PaymentTerms optional, LineItems a table with an Amount column.
    private static SchemaPackage Package() => new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

    [Fact]
    public void Scope_Holds_Extracted_Schema_Fields_And_Required_Ones()
    {
        var fields = new[]
        {
            Field("InvoiceNumber", "", 0.4m, FieldValidationStatus.Missing),    // required, not extracted: in scope
            Field("PaymentTerms", "", 0.4m, FieldValidationStatus.NeedsReview), // optional, not extracted: out
            Field("Amount", "5", 0.9m, FieldValidationStatus.Validated),        // table cell: in
            Field("VendorFax", "123", 0.3m, FieldValidationStatus.NeedsReview), // not in the schema: out
        };
        var scope = ReviewScope.Resolve(Package(), fields, fields)!;
        Assert.Equal(new[] { fields[0].Id, fields[2].Id }, fields.Where(f => scope.Visible.Contains(f.Id)).Select(f => f.Id));
    }

    [Fact]
    public void A_Field_Cleared_During_Review_Stays_In_Scope()
    {
        var original = Field("PaymentTerms", "keep me", 0.9m, FieldValidationStatus.Validated);
        var cleared = Field("PaymentTerms", "", 0.9m, FieldValidationStatus.Modified);
        cleared.Id = original.Id;
        Assert.Contains(original.Id, ReviewScope.Resolve(Package(), [cleared], [original])!.Visible);
    }

    [Fact]
    public void Without_A_Package_Everything_Is_In_Scope() =>
        Assert.Null(ReviewScope.Resolve(null, [Field("A", "x", 1m, FieldValidationStatus.Validated)], []));

    [Fact]
    public void Fields_Outside_The_Scope_Do_Not_Block_Approval()
    {
        var hidden = Field("VendorFax", "123", 0.3m, FieldValidationStatus.NeedsReview);
        var shown = Field("InvoiceNumber", "INV-1", 0.99m, FieldValidationStatus.Validated);
        var review = InReview(shown, hidden);

        Assert.Contains(review.GetApprovalBlockers(NoRequired), b => b.FieldName == "VendorFax");
        var scope = ReviewFieldScope.VisibleOnly(new HashSet<Guid> { review.OriginalFields[0].Id });
        Assert.Empty(review.GetApprovalBlockers(NoRequired, scope));

        review.Approve(UserA, null, "ok", NoRequired, Now, scope: scope);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void A_Required_Field_Blocks_Approval_Even_Outside_The_Scope()
    {
        var review = InReview(Field("InvoiceNumber", "", 0.3m, FieldValidationStatus.Missing));
        Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, ["InvoiceNumber"], Now, scope: ReviewFieldScope.VisibleOnly(new HashSet<Guid>())));
    }

    // ---- FR-7D.4: required fields from the schema package, matched by id; stored counts over the visible fields only.

    private static DocumentExtractionField[] InvoiceFields() =>
    [
        Field("Invoice Number", "INV-1", 0.99m, FieldValidationStatus.Validated),   // schema "InvoiceNumber": a name mismatch, still matched
        Field("Invoice Date", "2026-01-01", 0.99m, FieldValidationStatus.Validated),
        Field("Vendor Name", "ACME", 0.99m, FieldValidationStatus.Validated),
        Field("Total Amount", "10", 0.99m, FieldValidationStatus.Validated),
        Field("Description", "Pen", 0.99m, FieldValidationStatus.Validated),        // LineItems row 1 (required column)
        Field("Amount", "10", 0.99m, FieldValidationStatus.Validated),
        Field("Description", "", 0.99m, FieldValidationStatus.Validated),          // LineItems row 2: required cell is empty (only the required rule catches it)
        Field("Amount", "0", 0.99m, FieldValidationStatus.Validated),
        Field("VendorFax", "555", 0.3m, FieldValidationStatus.NeedsReview),        // outside the schema
    ];

    [Fact]
    public void Required_Fields_Are_Matched_By_Id_Including_Every_Row_Of_A_Required_Column()
    {
        var fields = InvoiceFields();
        var scope = ReviewScope.Resolve(Package(), fields, fields)!;
        Assert.Contains(fields[0].Id, scope.Required);
        Assert.Contains(fields[6].Id, scope.Required);
        Assert.DoesNotContain(fields[8].Id, scope.Visible);
        Assert.Empty(scope.MissingRequired);

        var review = InReview(fields);
        var blockers = review.GetApprovalBlockers(NoRequired, Resolve(review));
        var only = Assert.Single(blockers);
        Assert.Equal(("Description", true), (only.FieldName, only.Required));
    }

    private static ReviewFieldScope Resolve(Review review) => ReviewScope.Resolve(Package(), review.GetEffectiveFields(), review.OriginalFields)!;

    [Fact]
    public void Filling_The_Required_Cell_Lets_The_Review_Be_Approved()
    {
        var review = InReview(InvoiceFields());
        var cell = review.OriginalFields[6];
        review.Approve(UserA, [new FieldChange(cell.Id, "Ink")], "ok", NoRequired, Now, scope: Resolve(review));
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void A_Required_Field_That_Was_Never_Extracted_Blocks_As_Missing()
    {
        var fields = InvoiceFields().Where(f => f.FieldName != "Vendor Name").ToArray();
        var scope = ReviewScope.Resolve(Package(), fields, fields)!;
        Assert.Equal(["VendorName"], scope.MissingRequired);
        var review = InReview(fields);
        Assert.Contains(review.GetApprovalBlockers(NoRequired, Resolve(review)), b => b is { FieldName: "VendorName", Required: true, HasValue: false });
    }

    [Fact]
    public void Stored_Counts_Cover_Only_Visible_Fields()
    {
        var fields = InvoiceFields();
        var unscoped = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "Invoice", "Invoice Processing", "1", [ReviewReason.LowConfidence], fields, Now);
        var scoped = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d", "Invoice", "Invoice Processing", "1", [ReviewReason.LowConfidence], fields, Now,
            scope: ReviewScope.Resolve(Package(), fields, fields));
        Assert.Equal(1, unscoped.IssueCount);  // VendorFax still needs review
        Assert.Equal(0, scoped.IssueCount);    // VendorFax is outside the schema, so the queue shows no issue
    }

    [Fact]
    public void Tables_Are_Not_Listed_As_Missing_Because_Rows_Cannot_Be_Added_In_Review() =>
        Assert.DoesNotContain(ReviewFieldStructure.RequiredWithoutRows(Package().Schema), r => r.Name == "LineItems");

    private static ExtractedFieldDto Dto(string name, string value) =>
        new() { FieldId = Guid.NewGuid(), FieldName = name, FieldValue = value, Confidence = 0.99, PageNumber = 1, ValidationStatus = "Validated" };

    [Fact]
    public void Creation_Adds_A_Missing_Required_Field_From_The_Package_And_Flags_The_Review()
    {
        var e = new ExtractionCompletedEvent(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice", "Invoice Processing", "1", 0.99m,
            new[] { Dto("Invoice Number", "INV-1"), Dto("Invoice Date", "2026-01-01"), Dto("Total Amount", "10") },
            Array.Empty<ValidationErrorDto>(), false, DateTime.UtcNow);

        var evaluation = ReviewReasonEvaluator.Evaluate(e, null, new ReviewThresholds(), Package());
        Assert.Contains(ReviewReason.MissingRequiredField, evaluation.Reasons);
        Assert.Equal("Missing", Assert.Single(evaluation.Fields, f => f.FieldName == "VendorName").ValidationStatus);

        // Without a package nothing is required (the schema service is still a placeholder), as before.
        Assert.DoesNotContain(ReviewReason.MissingRequiredField, ReviewReasonEvaluator.Evaluate(e, null, new ReviewThresholds()).Reasons);
    }

    [Theory]
    [InlineData(80, 85, "Validated")]
    [InlineData(80, 75, "NeedsReview")]
    [InlineData(95, 92, "NeedsReview")]
    public void Field_Confidence_Threshold_Decides_Auto_Accepted_Or_Needs_Review(int threshold, double confidence, string expected)
    {
        var schema = new SchemaDefinition("Invoice Processing", "Invoice",
            [new BoldIdp.Domain.SchemaPackages.FieldDefinition("InvoiceNumber", FieldDataType.String, true, null, 1, confidenceThreshold: threshold)]);
        var basePkg = Package();
        var pkg = new SchemaPackage(basePkg.Metadata, basePkg.DocumentType, basePkg.SchemaName, schema, basePkg.Classifier, basePkg.Documentation);
        var e = new ExtractionCompletedEvent(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice", "Invoice Processing", "1", 0.99m,
            new[] { new ExtractedFieldDto { FieldId = Guid.NewGuid(), FieldName = "InvoiceNumber", FieldValue = "INV-1", Confidence = confidence, PageNumber = 1, ValidationStatus = "NeedsReview" } },
            Array.Empty<ValidationErrorDto>(), false, DateTime.UtcNow);
        var evaluation = ReviewReasonEvaluator.Evaluate(e, null, new ReviewThresholds(), pkg);
        Assert.Equal(expected, Assert.Single(evaluation.Fields).ValidationStatus);
    }

    [Fact]
    public void A_Required_Column_Missing_From_Every_Row_Gets_An_Empty_Cell_Per_Row_So_It_Can_Be_Filled_In()
    {
        var schema = new SchemaDefinition("Invoice Processing", "Invoice",
        [
            new BoldIdp.Domain.SchemaPackages.FieldDefinition("LineItems", FieldDataType.Table, false, null, 1, children:
            [
                new BoldIdp.Domain.SchemaPackages.FieldDefinition("Description", FieldDataType.String, false, null, 1),
                new BoldIdp.Domain.SchemaPackages.FieldDefinition("Amount", FieldDataType.Number, true, null, 2),
            ]),
        ]);
        var basePkg = Package();
        var pkg = new SchemaPackage(basePkg.Metadata, basePkg.DocumentType, basePkg.SchemaName, schema, basePkg.Classifier, basePkg.Documentation);
        var e = new ExtractionCompletedEvent(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice", "Invoice Processing", "1", 0.99m,
            new[] { Dto("Description", "Laptop"), Dto("Description", "Monitor") },
            Array.Empty<ValidationErrorDto>(), false, DateTime.UtcNow);

        var evaluation = ReviewReasonEvaluator.Evaluate(e, null, new ReviewThresholds(), pkg);

        var added = evaluation.Fields.Where(f => f.FieldName == "LineItems.Amount").ToList();
        Assert.Equal(2, added.Count);
        Assert.All(added, f => Assert.Equal("Missing", f.ValidationStatus));
        Assert.Contains(ReviewReason.MissingRequiredField, evaluation.Reasons);
    }
}
