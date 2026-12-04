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
    private static FieldDefinition Leaf(string name, int order) =>
        new(name, FieldDataType.String, false, null, order);

    private static readonly SchemaDefinition Schema = new("Invoice Processing", "Invoice",
    [
        Leaf("InvoiceNumber", 1),
        new FieldDefinition("LineItems", FieldDataType.Table, false, null, 3, children: [Leaf("Description", 1), Leaf("Amount", 2)]),
        new FieldDefinition("Payment", FieldDataType.Object, false, null, 4, children: [Leaf("Iban", 1)]),
    ]);

    private static DocumentExtractionField F(string name, string value) => new() { FieldName = name, FieldValue = value };

    private static JsonObject Build(params DocumentExtractionField[] fields) => StructuredPayload.Build(Schema, fields);

    [Fact]
    public void Simple_Fields_Tables_And_Groups_Follow_The_Schema()
    {
        var p = Build(F("Invoice Number", "INV-1"),
            F("Description", "Pen"), F("Amount", "3"), F("Description", "Ink"), F("Amount", "7"), F("Iban", "DE89"), F("VendorFax", "555"));
        Assert.Equal("""{"InvoiceNumber":"INV-1","LineItems":[{"Description":"Pen","Amount":"3"},{"Description":"Ink","Amount":"7"}],"Payment":{"Iban":"DE89"}}""",
            StructuredPayload.Serialize(p));
    }

    [Fact]
    public void Every_Schema_Field_Is_Present_So_Receivers_See_One_Shape() =>
        Assert.Equal("""{"InvoiceNumber":null,"LineItems":[],"Payment":{"Iban":null}}""", StructuredPayload.Serialize(Build()));

    [Fact]
    public void Indexed_Names_Place_Rows_Exactly()
    {
        var placements = ReviewFieldStructure.Place(["LineItems[2].Amount", "LineItems[x].Amount"], Schema);
        Assert.Equal(new ReviewFieldPlacement("LineItems.Amount", 2, false), placements[0]);
        Assert.Null(placements[1].SchemaPath);
    }

    private static Dictionary<string, object?> Tree(JsonObject p) => StructuredPayload.ToTree(JsonDocument.Parse(p.ToJsonString()).RootElement);

    [Fact]
    public void Xml_Nests_Rows_And_Values()
    {
        var xml = StructuredPayload.ToXml(Tree(Build(F("Invoice Number", "INV-1"), F("Amount", "3")))).ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        Assert.Contains("<InvoiceNumber>INV-1</InvoiceNumber>", xml);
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
