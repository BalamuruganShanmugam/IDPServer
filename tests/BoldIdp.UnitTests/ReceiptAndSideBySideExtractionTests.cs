using System.Text.Json;
using BoldIdp.Application.Extraction;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Two scanned samples: on 05_receipt.png the items ("Blueberry Muffin   $3.50") gave no fields because they have no colon, and on
/// 04_w2_form.png the SSN got "456-78-9123 Employer: TechCore Solutions" because two boxes on one line came back as one line of text.
/// </summary>
public sealed class ReceiptAndSideBySideExtractionTests
{
    private static string[] Pairs(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new SyncfusionLayoutFieldExtractor().Extract(doc.RootElement, "Syncfusion Smart Data Extraction")
            .Select(f => $"{f.Name}={f.Value}").ToArray();
    }

    private static string Page(string objects) => "{\"Pages\":[{\"PageNumber\":1,\"Width\":600,\"Height\":800,\"PageObjects\":[" + objects + "]}]}";

    private static string Text(string text, int top, int left = 60) =>
        "{\"Type\":\"Text\",\"Bounds\":[" + left + "," + top + ",300,14],\"Content\":{\"Text\":" + JsonSerializer.Serialize(text) + "},\"Confidence\":0.9}";

    [Fact]
    public void Two_boxes_on_one_line_are_two_fields()
    {
        var json = Page(Text("SSN: 456-78-9123 Employer: TechCore Solutions", 100) + "," + Text("Name: Robert John Mitchell", 80));

        Assert.Equal(["Ssn=456-78-9123", "Employer=TechCore Solutions", "Name=Robert John Mitchell"], Pairs(json));
    }

    [Theory]
    [InlineData("Date: 12/18/2024 Time: 2:45 PM", new[] { "Date: 12/18/2024", "Time: 2:45 PM" })]
    [InlineData("Transaction ID: TXN-789456 Payment Method: Card", new[] { "Transaction ID: TXN-789456", "Payment Method: Card" })]
    [InlineData("Website: https://example.com", new[] { "Website: https://example.com" })]
    [InlineData("Note: ship to: dock 4", new[] { "Note: ship to: dock 4" })]
    [InlineData("Remarks: Attention: urgent", new[] { "Remarks: Attention: urgent" })]
    [InlineData("PO Number: PO-2024-56789 BILL TO:", new[] { "PO Number: PO-2024-56789 BILL TO:" })]
    [InlineData("Opening Balance: $1,250.00 Closing Balance: $980.50", new[] { "Opening Balance: $1,250.00", "Closing Balance: $980.50" })]
    [InlineData("Name: Robert John Mitchell Address: 12 Main St", new[] { "Name: Robert John Mitchell", "Address: 12 Main St" })]
    [InlineData("Bank: Chase Bank Account Number: 1234", new[] { "Bank: Chase Bank", "Account Number: 1234" })]
    [InlineData("Name: Robert Mitchell Date of Birth: 01/02/1980", new[] { "Name: Robert Mitchell", "Date of Birth: 01/02/1980" })]
    [InlineData("Ship To: Warehouse 4 Billing Address: 1 Main St", new[] { "Ship To: Warehouse 4", "Billing Address: 1 Main St" })]
    [InlineData("Ship To: Warehouse Seattle Date: 01/02/2025", new[] { "Ship To: Warehouse Seattle", "Date: 01/02/2025" })]
    [InlineData("Invoice #: INV-1 Invoice Date: 12/18/2024 Due Date: 01/17/2025", new[] { "Invoice #: INV-1", "Invoice Date: 12/18/2024", "Due Date: 01/17/2025" })]
    [InlineData("Payment Method: Card Transaction ID: TXN-1", new[] { "Payment Method: Card", "Transaction ID: TXN-1" })]
    [InlineData("Subject: Re: Invoice 1234", new[] { "Subject: Re: Invoice 1234" })]
    [InlineData("Time: 10:30:15 AM", new[] { "Time: 10:30:15 AM" })]
    [InlineData("Notes: Customer said: deliver after 5pm", new[] { "Notes: Customer said: deliver after 5pm" })]
    public void Inline_pairs_split_only_at_a_capitalised_label_after_a_value(string line, string[] expected)
    {
        Assert.Equal(expected, InlinePairSplitter.Split(line));
    }

    [Fact]
    public void Receipt_items_one_line_each_are_read_as_label_and_amount()
    {
        var json = Page(
            Text("Date: 12/18/2024", 100) + "," +
            Text("Caffe Latte (Grande) $4.75", 140) + "," +
            Text("Blueberry Muffin $3.50", 160) + "," +
            Text("Subtotal $19.20", 200));

        Assert.Equal(["Date=12/18/2024", "Caffe latte (grande)=$4.75", "Blueberry muffin=$3.50", "Subtotal=$19.20"], Pairs(json));
    }

    [Fact]
    public void Receipt_items_in_one_block_are_read()
    {
        var json = Page(Text("Caffe Latte (Grande) $4.75\nBlueberry Muffin $3.50\nBottle Water $2.00\nHam & Cheese Sandwich $8.95", 140));

        Assert.Equal(["Caffe latte (grande)=$4.75", "Blueberry muffin=$3.50", "Bottle water=$2.00", "Ham & cheese sandwich=$8.95"], Pairs(json));
    }

    [Fact]
    public void A_name_column_and_a_price_column_are_paired_in_order()
    {
        var json = Page(
            "{\"Type\":\"Text\",\"Bounds\":[130,430,200,120],\"Content\":{\"Text\":\"Caffe Latte (Grande)\\nBlueberry Muffin\\nBottle Water\\nHam & Cheese Sandwich\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Text\",\"Bounds\":[640,430,50,120],\"Content\":{\"Text\":\"$4.75\\n$3.50\\n$2.00\\n$8.95\"},\"Confidence\":0.9}");

        Assert.Equal(["Caffe latte (grande)=$4.75", "Blueberry muffin=$3.50", "Bottle water=$2.00", "Ham & cheese sandwich=$8.95"], Pairs(json));
    }

    [Fact]
    public void Columns_of_different_lengths_are_not_guessed()
    {
        var json = Page(
            "{\"Type\":\"Text\",\"Bounds\":[130,430,200,120],\"Content\":{\"Text\":\"Caffe Latte\\nBlueberry Muffin\\nBottle Water\"},\"Confidence\":0.9}," +
            "{\"Type\":\"Text\",\"Bounds\":[640,430,50,120],\"Content\":{\"Text\":\"$4.75\\n$3.50\"},\"Confidence\":0.9}");

        Assert.Empty(Pairs(json));
    }

    [Fact]
    public void Addresses_phone_numbers_and_table_rows_are_not_amount_pairs()
    {
        var json = Page(
            Text("Seattle, WA 98101", 60) + "," +
            Text("Phone (206) 555-0147", 80) + "," +
            Text("Description Qty Price\nWidget 2 $5.00\nGadget 1 $3.00", 120));

        Assert.DoesNotContain(Pairs(json), p => p.StartsWith("Seattle", StringComparison.Ordinal) || p.StartsWith("Phone", StringComparison.Ordinal) || p.StartsWith("Widget=", StringComparison.Ordinal));
    }
}
