using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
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
        Assert.Equal(new[] { fields[0].Id, fields[2].Id }, fields.Where(f => scope.Contains(f.Id)).Select(f => f.Id));
    }

    [Fact]
    public void A_Field_Cleared_During_Review_Stays_In_Scope()
    {
        var original = Field("PaymentTerms", "keep me", 0.9m, FieldValidationStatus.Validated);
        var cleared = Field("PaymentTerms", "", 0.9m, FieldValidationStatus.Modified);
        cleared.Id = original.Id;
        Assert.Contains(original.Id, ReviewScope.Resolve(Package(), [cleared], [original])!);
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
        var scope = new HashSet<Guid> { review.OriginalFields[0].Id };
        Assert.Empty(review.GetApprovalBlockers(NoRequired, scope));

        review.Approve(UserA, null, "ok", NoRequired, Now, reviewScope: scope);
        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void A_Required_Field_Blocks_Approval_Even_Outside_The_Scope()
    {
        var review = InReview(Field("InvoiceNumber", "", 0.3m, FieldValidationStatus.Missing));
        Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, ["InvoiceNumber"], Now, reviewScope: new HashSet<Guid>()));
    }
}
