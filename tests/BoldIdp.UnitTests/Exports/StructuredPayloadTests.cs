using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>FR-7D.5: exports shaped like the schema, nested as ABBYY Vantage exports them.</summary>
public sealed class StructuredPayloadTests
{
    private static FieldDefinition Leaf(string name, int order, bool multiple = false) =>
        new(name, FieldDataType.String, false, null, null, null, order, multipleItems: multiple);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1),
        Leaf("PoNumbers", 2, multiple: true),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, null, null, 3, children: [Leaf("Description", 1), Leaf("Amount", 2)]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, null, null, 4, children: [Leaf("Iban", 1)]),
        new FieldDefinition("Accounts", FieldDataType.Object, false, null, null, null, 5, multipleItems: true, children:
        [
            Leaf("AccountNumber", 1),
            new FieldDefinition("Transactions", FieldDataType.Table, false, null, null, null, 2, children: [Leaf("Date", 1)]),
        ]),
    ]);

    private static DocumentExtractionField F(string name, string value) => new() { FieldName = name, FieldValue = value };

    private static JsonObject Build(params DocumentExtractionField[] fields) => StructuredPayload.Build(Schema, fields);

    [Fact]
    public void Simple_Fields_Lists_Tables_And_Groups_Follow_The_Schema()
    {
        var p = Build(F("Invoice Number", "INV-1"), F("PoNumbers", "PO-1"), F("PoNumbers", "PO-2"),
            F("Description", "Pen"), F("Amount", "3"), F("Description", "Ink"), F("Amount", "7"), F("Iban", "DE89"), F("VendorFax", "555"));
        Assert.Equal("""{"InvoiceNumber":"INV-1","PoNumbers":["PO-1","PO-2"],"LineItems":[{"Description":"Pen","Amount":"3"},{"Description":"Ink","Amount":"7"}],"Payment":{"Iban":"DE89"},"Accounts":[]}""",
            StructuredPayload.Serialize(p));
    }

    [Fact]
    public void Every_Schema_Field_Is_Present_So_Receivers_See_One_Shape() =>
        Assert.Equal("""{"InvoiceNumber":null,"PoNumbers":[],"LineItems":[],"Payment":{"Iban":null},"Accounts":[]}""", StructuredPayload.Serialize(Build()));

    [Fact]
    public void A_Repeating_Group_Nests_Each_Items_Own_Table_Rows_As_In_Abbyy()
    {
        var p = Build(
            F("Accounts[1].AccountNumber", "111"), F("Accounts[1].Transactions[1].Date", "2026-01-01"), F("Accounts[1].Transactions[2].Date", "2026-01-02"),
            F("Accounts[2].AccountNumber", "222"), F("Accounts[2].Transactions[1].Date", "2026-02-01"));
        Assert.Equal("""[{"AccountNumber":"111","Transactions":[{"Date":"2026-01-01"},{"Date":"2026-01-02"}]},{"AccountNumber":"222","Transactions":[{"Date":"2026-02-01"}]}]""",
            p["Accounts"]!.ToJsonString());
    }

    [Fact]
    public void Nested_Rows_Without_An_Item_Number_Go_To_The_First_Item()
    {
        var p = Build(F("AccountNumber", "111"), F("AccountNumber", "222"), F("Date", "2026-01-01"), F("Date", "2026-01-02"));
        Assert.Equal("""[{"AccountNumber":"111","Transactions":[{"Date":"2026-01-01"},{"Date":"2026-01-02"}]},{"AccountNumber":"222","Transactions":[]}]""",
            p["Accounts"]!.ToJsonString());
    }

    [Fact]
    public void Indexed_Names_Place_Rows_And_Items_Exactly()
    {
        var placements = ReviewFieldStructure.Place(["LineItems[2].Amount", "Accounts[2].Transactions[3].Date", "Accounts[2].AccountNumber", "LineItems[x].Amount"], Schema);
        Assert.Equal(new ReviewFieldPlacement("LineItems.Amount", 2, false), placements[0]);
        Assert.Equal(new ReviewFieldPlacement("Accounts.Transactions.Date", 3, false, 2), placements[1]);
        Assert.Equal(new ReviewFieldPlacement("Accounts.AccountNumber", 2, false), placements[2]);
        Assert.Null(placements[3].SchemaPath);
    }

    private static Dictionary<string, object?> Tree(JsonObject p) => StructuredPayload.ToTree(JsonDocument.Parse(p.ToJsonString()).RootElement);

    [Fact]
    public void Xml_Nests_Rows_And_Values()
    {
        var xml = StructuredPayload.ToXml(Tree(Build(F("Invoice Number", "INV-1"), F("PoNumbers", "PO-1"), F("Amount", "3")))).ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        Assert.Contains("<InvoiceNumber>INV-1</InvoiceNumber>", xml);
        Assert.Contains("<PoNumbers><Value>PO-1</Value></PoNumbers>", xml);
        Assert.Contains("<LineItems><Row><Description></Description><Amount>3</Amount></Row></LineItems>", xml);
    }

    [Fact]
    public void Csv_Flattens_To_Indexed_Paths_In_One_Record()
    {
        var csv = StructuredPayload.ToCsv(Tree(Build(F("Invoice Number", "=INV"), F("Amount", "3"), F("Amount", "7"))));
        var lines = csv.Split('\n');
        Assert.Contains("\"LineItems[2].Amount\"", lines[0]);
        Assert.StartsWith("\"'=INV\"", lines[1]);
    }

    [Fact]
    public void Mapping_Can_Name_A_Table_Or_A_Group_Path()
    {
        var values = JsonNode.Parse("""{"LineItems":[{"Amount":"3"},{"Amount":"7"}],"Payment":{"Iban":"DE89"},"Notes":[]}""")!.AsObject();
        MappingEntryDefinition E(string schema, string target, bool req = false) => new(schema, target, MappingTransform.None, false, null, null, null, req);
        MappingDefinition M(params MappingEntryDefinition[] entries) => new(MappingDestination.CustomApi, entries, new ApiConfigurationDefinition("https://example.com/api"));
        Assert.False(new PayloadBuilder().Build(M(E("Notes", "notes", req: true)), values).Success); // an empty list is no value
        var ok = new PayloadBuilder().Build(M(E("LineItems", "lines"), E("payment.iban", "iban")), values);
        Assert.Equal("""{"iban":"DE89","lines":[{"Amount":"3"},{"Amount":"7"}]}""", ok.Snapshot);
    }
}
