using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>
/// Fields carry a permanent id, so a save tells a rename from a removal plus a new field without asking; only fields saved before ids
/// existed are still guessed.
/// </summary>
public sealed class SchemaFieldIdTests
{
    private static FieldDefinition F(string name, string? id, FieldDataType type = FieldDataType.String, int order = 1, IReadOnlyList<FieldDefinition>? children = null, int? threshold = null) =>
        new(name, type, false, null, order, children: children, confidenceThreshold: threshold, id: id);

    private static SchemaDefinition S(params FieldDefinition[] fields) => new("Invoice", "Invoice", fields);

    [Fact]
    public void A_field_whose_id_moved_to_another_name_is_a_rename_even_among_several_same_type_changes()
    {
        var before = S(F("InvoiceNo", "a"), F("Vendor", "b"), F("Notes", "c"));
        var after = S(F("InvoiceNumber", "a"), F("Supplier", "b"), F("Notes", "c"));

        var changes = SchemaChangeAnalyzer.FindChanges(before, after);

        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Renamed && c.Path == "InvoiceNo" && c.NewPath == "InvoiceNumber");
        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Renamed && c.Path == "Vendor" && c.NewPath == "Supplier");
    }

    [Fact]
    public void A_deleted_field_and_a_new_one_of_the_same_type_are_a_removal_and_an_addition_not_a_guessed_rename()
    {
        var before = S(F("InvoiceNo", "a"), F("Fax", "b"));
        var after = S(F("InvoiceNo", "a"), F("Email", "new"));

        var changes = SchemaChangeAnalyzer.FindChanges(before, after);

        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Removed && c.Path == "Fax");
        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Added && c.Path == "Email");
        Assert.DoesNotContain(changes, c => c.Kind == SchemaFieldChangeKind.Renamed);
    }

    [Fact]
    public void A_new_field_without_an_id_yet_is_not_taken_for_a_renamed_field_that_has_one()
    {
        // The editor keeps ids: InvoiceNo still has its id, the new field has none yet.
        var before = S(F("InvoiceNo", "a"), F("Fax", "b"));
        var after = S(F("InvoiceNo", "a"), F("Email", null));

        var changes = SchemaChangeAnalyzer.FindChanges(before, after);

        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Removed && c.Path == "Fax");
        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Added && c.Path == "Email");
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void A_caller_that_sends_no_ids_is_compared_as_before()
    {
        var before = S(F("Fax", "b"), F("Total", "t", FieldDataType.Number, 2));
        var after = S(F("Email", null), F("Total", null, FieldDataType.Number, 2));

        var change = Assert.Single(SchemaChangeAnalyzer.FindChanges(before, after));
        Assert.Equal(SchemaFieldChangeKind.Renamed, change.Kind);
    }

    [Fact]
    public void A_renamed_table_carries_its_columns_by_id()
    {
        var before = S(F("Items", "t", FieldDataType.Table, children: [F("Qty", "q", FieldDataType.Number), F("Price", "p", FieldDataType.Number, 2)]));
        var after = S(F("LineItems", "t", FieldDataType.Table, children: [F("Quantity", "q", FieldDataType.Number), F("Price", "p", FieldDataType.Number, 2)]));

        var changes = SchemaChangeAnalyzer.FindChanges(before, after);

        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Renamed && c.Path == "Items" && c.NewPath == "LineItems");
        Assert.Contains(changes, c => c.Kind == SchemaFieldChangeKind.Renamed && c.Path is "LineItems.Qty" or "Items.Qty" && c.NewPath == "LineItems.Quantity");
        Assert.DoesNotContain(changes, c => c.Kind is SchemaFieldChangeKind.Removed or SchemaFieldChangeKind.Added);
    }

    [Fact]
    public void Fields_saved_before_ids_existed_are_still_guessed_once()
    {
        var before = S(F("InvoiceNo", null), F("Total", null, FieldDataType.Number, 2));
        var after = S(F("InvoiceNumber", null), F("Total", null, FieldDataType.Number, 2));

        var change = Assert.Single(SchemaChangeAnalyzer.FindChanges(before, after));
        Assert.Equal(SchemaFieldChangeKind.Renamed, change.Kind);
    }

    [Fact]
    public void Ensure_keeps_ids_fills_missing_ones_replaces_repeated_ones_and_keeps_settings()
    {
        var n = 0;
        var schema = S(F("A", "a", threshold: 70), F("B", null), F("C", "a"), F("T", null, FieldDataType.Table, children: [F("Col", null)]));

        var ensured = SchemaFieldIds.Ensure(schema, () => $"new{++n}");

        Assert.Equal(["a", "new1", "new2", "new3"], ensured.Fields.Select(f => f.Id!).ToList());
        Assert.Equal("new4", ensured.Fields[3].Children[0].Id);
        Assert.Equal(70, ensured.Fields[0].ConfidenceThreshold);
        Assert.True(SchemaFieldIds.AllHaveIds(ensured));
        Assert.False(SchemaFieldIds.AllHaveIds(schema));
        // Ids are not content: the schema is still equal, and an already complete schema is returned as it is.
        Assert.Equal(schema, ensured);
        Assert.Same(ensured, SchemaFieldIds.Ensure(ensured));
    }

    [Fact]
    public void The_id_round_trips_through_json_and_is_absent_on_old_json()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(F("InvoiceNo", "abc"), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Contains("\"id\":\"abc\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<FieldDefinition>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal("abc", back.Id);
        var old = System.Text.Json.JsonSerializer.Deserialize<FieldDefinition>("{\"name\":\"X\",\"dataType\":\"string\",\"required\":false,\"displayOrder\":1}", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Null(old.Id);
    }
}
