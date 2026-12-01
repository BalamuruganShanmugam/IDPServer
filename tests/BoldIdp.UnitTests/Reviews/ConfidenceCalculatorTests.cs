using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

public sealed class ConfidenceCalculatorTests
{
    [Fact]
    public void Placeholder_And_Empty_Fields_Are_Excluded()
    {
        var overall = ConfidenceCalculator.Overall(new (string?, string?, decimal)[]
        {
            ("FileName", "a.png", 1m), ("Document Type", "image/png", 1m), ("File Size", "10", 1m),
            ("Total", "10.00", 0.5m), ("Tax", "", 1m)
        });
        Assert.Equal(0.5m, overall);
    }

    [Fact]
    public void Accepts_Both_Scales()
    {
        Assert.Equal(0.55m, ConfidenceCalculator.Overall(new (string?, string?, decimal)[] { ("Total", "1", 55m) }));
        Assert.Equal(0.55m, ConfidenceCalculator.Overall(new (string?, string?, decimal)[] { ("Total", "1", 0.55m) }));
    }

    [Fact]
    public void No_Business_Fields_Yields_Zero_Not_A_Default()
    {
        Assert.Equal(0m, ConfidenceCalculator.Overall(new (string?, string?, decimal)[] { ("FileName", "a", 1m) }));
    }

    [Fact]
    public void Review_Summary_Uses_The_Same_Model()
    {
        var fields = new[] { Field("Total", "1", 0.5m, FieldValidationStatus.Validated), Field("FileName", "a.png", 1m, FieldValidationStatus.Validated) };
        Assert.Equal(0.5m, ReviewSummaryCalculator.Calculate(fields).OverallConfidence);
    }
}

public sealed class FieldReviewStateTests
{
    [Fact]
    public void Field_Lifecycle_Is_Derived_From_Review_Actions()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        var vendor = review.OriginalFields.Single(f => f.FieldName == "VendorName");
        string StateOf(string name) => BoldIdp.Application.Reviews.Workspace.GetReviewWorkspaceQueryHandler.ReviewState(review.GetEffectiveFields().Single(f => f.FieldName == name));

        Assert.Equal("NeedsReview", StateOf("InvoiceNumber"));
        Assert.Equal("AutoAccepted", StateOf("VendorName"));

        review.SaveDraft(UserA, new[] { new FieldChange(invoice.Id, "INV-1"), new FieldChange(vendor.Id, "ACME 2") }, null, TimeSpan.FromMinutes(5), Now);
        Assert.Equal("Validated", StateOf("InvoiceNumber"));
        Assert.Equal("Corrected", StateOf("VendorName"));
    }
}
