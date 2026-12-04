using BoldIdp.Application.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class PayloadFieldMapperTests
{
    private static Dictionary<string, object?> Payload() => new()
    {
        ["invoiceNumber"] = "INV-1",
        ["totalAmount"] = "1250",
        ["vendorName"] = "Contoso",
        ["LineItems"] = new List<object?>
        {
            new Dictionary<string, object?> { ["description"] = "Pen", ["amount"] = "3" },
            new Dictionary<string, object?> { ["description"] = "Ink", ["amount"] = "7.456" },
        },
        ["Payment"] = new Dictionary<string, object?> { ["dueDate"] = "2026-01-15" },
    };

    private static Dictionary<string, string> Config(string rulesJson) =>
        new() { [PayloadFieldMapper.ConfigKey] = $"{{\"Purchase Invoice\":{rulesJson}}}" };

    [Fact]
    public void Without_rules_the_payload_is_unchanged()
    {
        var mapped = PayloadFieldMapper.Apply(Payload(), PayloadFieldMapper.Resolve(new Dictionary<string, string>(), "Purchase Invoice"));
        Assert.Equal(["invoiceNumber", "totalAmount", "vendorName", "LineItems", "Payment"], mapped.Keys);
        Assert.Equal("1250", mapped["totalAmount"]);
    }

    [Fact]
    public void Rules_are_found_by_schema_name_ignoring_case_and_punctuation_and_unknown_schemas_get_none()
    {
        var config = Config("{\"invoiceNumber\":{\"name\":\"InvoiceNo\"}}");
        Assert.Single(PayloadFieldMapper.Resolve(config, "purchase_invoice"));
        Assert.Empty(PayloadFieldMapper.Resolve(config, "Receipt"));
        Assert.Empty(PayloadFieldMapper.Resolve(config, null));
        Assert.Empty(PayloadFieldMapper.Resolve(new Dictionary<string, string> { [PayloadFieldMapper.ConfigKey] = "not json" }, "Purchase Invoice"));
    }

    [Fact]
    public void Renames_and_drops_fields_including_table_columns_and_group_members()
    {
        var rules = PayloadFieldMapper.Resolve(Config("""
            {"invoiceNumber":{"name":"InvoiceNo"},"vendorName":{"exclude":true},"totalAmount":{"format":"number:2"},
             "LineItems":{"name":"Lines"},"lineitems.amount":{"name":"Amt","format":"number:2"},"LineItems.description":{"exclude":true},
             "Payment.dueDate":{"format":"date:dd/MM/yyyy"}}
            """), "Purchase Invoice");
        var mapped = PayloadFieldMapper.Apply(Payload(), rules);

        // Formats saved by older mappings are ignored: values are sent as reviewed.
        Assert.Equal(["InvoiceNo", "totalAmount", "Lines", "Payment"], mapped.Keys);
        Assert.Equal("1250", mapped["totalAmount"]);
        var lines = Assert.IsType<List<object?>>(mapped["Lines"]);
        Assert.Equal(["Amt"], ((IReadOnlyDictionary<string, object?>)lines[0]!).Keys);
        Assert.Equal("3", ((IReadOnlyDictionary<string, object?>)lines[0]!)["Amt"]);
        Assert.Equal("7.456", ((IReadOnlyDictionary<string, object?>)lines[1]!)["Amt"]);
        Assert.Equal("2026-01-15", ((IReadOnlyDictionary<string, object?>)mapped["Payment"]!)["dueDate"]);
    }

    [Fact]
    public void Dropping_a_table_or_group_drops_everything_in_it()
    {
        var mapped = PayloadFieldMapper.Apply(Payload(), PayloadFieldMapper.Resolve(Config("{\"LineItems\":{\"exclude\":true},\"Payment\":{\"exclude\":true}}"), "Purchase Invoice"));
        Assert.Equal(["invoiceNumber", "totalAmount", "vendorName"], mapped.Keys);
    }

    [Fact]
    public void A_name_clash_keeps_both_values()
    {
        var mapped = PayloadFieldMapper.Apply(Payload(), PayloadFieldMapper.Resolve(Config("{\"vendorName\":{\"name\":\"invoiceNumber\"}}"), "Purchase Invoice"));
        Assert.Equal("INV-1", mapped["invoiceNumber"]);
        Assert.Equal("Contoso", mapped["invoiceNumber_2"]);
    }
}
