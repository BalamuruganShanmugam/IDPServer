using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>0001: the total rule of the built-in invoice schema counts the discount, so a correct invoice can be approved.</summary>
public sealed class InvoiceTotalRuleTests
{
    private static readonly SchemaDefinition Invoice = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!.Schema;

    private static Dictionary<string, string?> Values(string? subtotal, string? discount, string? tax, string? total) => new()
    {
        ["InvoiceNumber"] = "INV-1",
        ["SubtotalAmount"] = subtotal,
        ["DiscountAmount"] = discount,
        ["TaxAmount"] = tax,
        ["TotalAmount"] = total
    };

    private static bool Fails(Dictionary<string, string?> values) =>
        SchemaRuleEvaluator.Violations(Invoice, values).Any(v => v.Rule.Id == "invoice-total-check");

    [Theory]
    [InlineData("10500.00", "500.00", "1890.00", "11890.00")] // Sample_Invoice_Schema_Matching.pdf
    [InlineData("$10,500.00", "$500.00", "$1,890.00", "$11,890.00")]
    [InlineData("10500.00", "-500.00", "1890.00", "11890.00")] // the discount is printed as a negative amount
    [InlineData("4690.00", null, "844.20", "5534.20")]
    [InlineData("4690.00", "", "844.20", "5534.20")]
    [InlineData("4690.00", "0", "844.20", "5534.20")]
    public void A_correct_invoice_passes(string subtotal, string? discount, string tax, string total) =>
        Assert.False(Fails(Values(subtotal, discount, tax, total)));

    [Theory]
    [InlineData("10500.00", "500.00", "1890.00", "11990.00")]
    [InlineData("10500.00", "-500.00", "1890.00", "11990.00")]
    [InlineData("10500.00", "500.00", "1890.00", "12390.00")]  // the discount was not deducted
    [InlineData("10500.00", "-500.00", "1890.00", "12390.00")]
    [InlineData("10500.00", "500.00", "1890.00", "12890.00")]  // the discount was added
    [InlineData("10500.00", "-500.00", "1890.00", "12890.00")]
    [InlineData("4690.00", null, "844.20", "5600.00")]
    [InlineData("4690.00", "0", "844.20", "5600.00")]
    public void A_wrong_total_still_fails(string subtotal, string? discount, string tax, string total) =>
        Assert.True(Fails(Values(subtotal, discount, tax, total)));

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "500.00")]
    public void A_missing_subtotal_is_reported_as_not_checked_and_not_as_wrong(string? subtotal, string? discount)
    {
        var values = Values(subtotal, discount, "1890.00", "11890.00");
        Assert.False(Fails(values));
        Assert.Contains(SchemaRuleEvaluator.NotEvaluated(Invoice, values), v => v.Rule.Id == "invoice-total-check" && v.Fields[0] == "subtotalAmount");
    }

    [Fact]
    public void The_message_names_the_discount_and_the_rule_is_valid()
    {
        Assert.Contains("Discount", Invoice.Rules.Single(r => r.Id == "invoice-total-check").Message, StringComparison.Ordinal);
        Assert.Empty(SchemaRuleChecks.Check(Invoice));
    }
}
