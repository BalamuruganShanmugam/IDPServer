using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Infrastructure.Repositories.InMemory;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Schema changes reach the package's own references and every destination's field mapping.</summary>
public sealed class SchemaChangePropagationTests
{
    private static FieldDefinition Leaf(string name, FieldDataType type = FieldDataType.String) => new(name, type, false, null, 1);

    private static FieldDefinition Table(string name, params FieldDefinition[] columns) => new(name, FieldDataType.Table, false, null, 1, children: columns);

    private static SchemaDefinition Schema(params FieldDefinition[] fields) => new("Invoice", "Invoice", fields);

    private static SchemaFieldChange Renamed(string from, string to) => new(SchemaFieldChangeKind.Renamed, from, to);

    private static SchemaFieldChange Removed(string path) => new(SchemaFieldChangeKind.Removed, path);

    // ---- analyzer ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_renamed_table_is_one_change_and_its_columns_move_with_it()
    {
        var changes = SchemaChangeAnalyzer.FindChanges(
            Schema(Leaf("Total"), Table("LineItems", Leaf("Description"), Leaf("Amount", FieldDataType.Number))),
            Schema(Leaf("Total"), Table("Lines", Leaf("Description"), Leaf("Amount", FieldDataType.Number), Leaf("Tax", FieldDataType.Number))));
        Assert.Equal(["Renamed: LineItems to Lines", "Added: Lines.Tax"], changes.Select(c => c.Describe()));
    }

    [Fact]
    public void A_guessed_rename_can_be_a_removal_plus_a_new_field()
    {
        var before = Schema(Leaf("InvoiceNumber"));
        var after = Schema(Leaf("InvoiceNo"));
        Assert.Equal(["Renamed: InvoiceNumber to InvoiceNo"], SchemaChangeAnalyzer.FindChanges(before, after).Select(c => c.Describe()));
        Assert.Equal(["Removed: InvoiceNumber", "Added: InvoiceNo"], SchemaChangeAnalyzer.FindChanges(before, after, ["invoicenumber"]).Select(c => c.Describe()));
        Assert.Empty(SchemaChangeAnalyzer.FindBreakingChanges(Schema(Leaf("A")), Schema(Leaf("A"), Leaf("B"))));
    }

    [Fact]
    public void Aliases_confidence_required_display_name_and_rules_are_changes_that_reprocess_but_not_breaking()
    {
        var before = new SchemaDefinition("Invoice", "Invoice",
            [new FieldDefinition("Total", FieldDataType.Number, false, ["Amount"], 1, "Total"), Table("LineItems", new FieldDefinition("Qty", FieldDataType.Number, false, null, 1))],
            [new SchemaRuleDefinition("positive", SchemaRuleType.CustomExpression, SchemaRuleSeverity.Error, "Total > 0", "Total must be positive"),
             new SchemaRuleDefinition("old", SchemaRuleType.CustomExpression, SchemaRuleSeverity.Warning, "Total < 1000000", "Too big")]);
        var after = new SchemaDefinition("Invoice", "Invoice",
            [new FieldDefinition("Total", FieldDataType.Number, true, ["Amount", "Grand Total"], 2, "Invoice Total", confidenceThreshold: 90),
             Table("Lines", new FieldDefinition("Qty", FieldDataType.Number, false, ["Quantity"], 1))],
            [new SchemaRuleDefinition("positive", SchemaRuleType.CustomExpression, SchemaRuleSeverity.Error, "Total >= 0", "Total must be positive"),
             new SchemaRuleDefinition("new", SchemaRuleType.CustomExpression, SchemaRuleSeverity.Warning, "Total != 0", "Zero total")]);

        var changes = SchemaChangeAnalyzer.FindChanges(before, after);

        Assert.Equal(
        [
            "Renamed: LineItems to Lines",
            "Settings changed: Total (aliases, confidence default to 90, now required, display name)",
            "Settings changed: Lines.Qty (aliases)",
            "Rule edited: positive",
            "Rule added: new",
            "Rule removed: old",
        ], changes.Select(c => c.Describe()));
        Assert.Equal(["Renamed: LineItems to Lines"], SchemaChangeAnalyzer.FindBreakingChanges(before, after));
        // Display order alone is not a change.
        Assert.Empty(SchemaChangeAnalyzer.FindChanges(Schema(new FieldDefinition("A", FieldDataType.String, false, null, 1)), Schema(new FieldDefinition("A", FieldDataType.String, false, null, 5))));
    }

    [Fact]
    public void Settings_and_rule_changes_leave_destination_mappings_alone()
    {
        var config = """{"url":"https://x","fieldMappings":"{\"Invoice\":{\"Total\":{\"name\":\"amount\"}}}"}""";
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.RESTWebhook, config, "Invoice",
            [new SchemaFieldChange(SchemaFieldChangeKind.SettingsChanged, "Total", Detail: "aliases"), new SchemaFieldChange(SchemaFieldChangeKind.RuleChanged, "Total", Detail: "edited")]);
        Assert.False(result.Changed);
        Assert.Empty(result.Notes);
        Assert.Equal("Total", PackageFieldReferences.Map("Total", [new SchemaFieldChange(SchemaFieldChangeKind.RuleChanged, "Total", Detail: "removed")]));
    }

    // ---- package references --------------------------------------------------------------------------------------

    [Fact]
    public void Package_mapping_and_tests_follow_a_rename_and_drop_a_removed_field()
    {
        var meta = new PackageMetadata(new PackageId("invoice"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SchemaSource.TenantDefined, true);
        var mapping = new MappingDefinition(MappingDestination.Custom, [new MappingEntryDefinition("InvoiceNumber", "invoice_no"), new MappingEntryDefinition("Vendor", "vendor"), new MappingEntryDefinition("Total", "total")]);
        var test = new TestDefinition("sample.pdf", "Invoice", "Invoice", ["InvoiceNumber", "Vendor"], null);
        var package = new SchemaPackage(meta, "Invoice", "Invoice", Schema(Leaf("InvoiceNo"), Leaf("Total")), new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), [mapping], [test]);

        var updated = PackageFieldReferences.Reconcile(package, [Renamed("InvoiceNumber", "InvoiceNo"), Removed("Vendor")]);

        Assert.Equal(["InvoiceNo", "Total"], updated.Mappings.Single().Entries.Select(e => e.SchemaField));
        Assert.Equal(["invoice_no", "total"], updated.Mappings.Single().Entries.Select(e => e.TargetField));
        Assert.Equal(["InvoiceNo"], updated.Tests.Single().ExpectedFields);
        Assert.Equal("LineItems2.Amount", PackageFieldReferences.Map("LineItems.Amount", [Renamed("LineItems", "LineItems2")]));
        Assert.Null(PackageFieldReferences.Map("LineItems.Amount", [Removed("LineItems")]));
        Assert.Same(package, PackageFieldReferences.Reconcile(package, [new SchemaFieldChange(SchemaFieldChangeKind.Added, "X")]));
    }

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    [Fact]
    public async Task Saving_a_schema_is_not_blocked_by_its_export_mapping_and_reports_the_field_changes()
    {
        var repo = new InMemorySchemaPackageRepository(new NoSystemPackages());
        var created = await new CreateBlankPackageCommandHandler(repo, TimeProvider.System, new GuidPackageIdGenerator())
            .Handle(new CreateBlankPackageCommand(new CreateBlankPackageRequest("Statements", null, "Statement", null), true), default);
        var id = created.Package!.Summary.Id;
        var handler = new SaveArtifactCommandHandler(repo, TimeProvider.System);
        var schema = await handler.Handle(new SaveArtifactCommand(id, created.Package.Summary.PackageVersion,
            new SchemaArtifactChange(new SchemaDefinition("Statements", "Statement", [Leaf("DocumentNumber"), Leaf("Total", FieldDataType.Number)])), true, true), default);
        var mapped = await handler.Handle(new SaveArtifactCommand(id, schema.Package!.Summary.PackageVersion,
            new MappingArtifactChange([new MappingDefinition(MappingDestination.Custom, [new MappingEntryDefinition("DocumentNumber", "doc_no"), new MappingEntryDefinition("Total", "total")])]), true), default);
        Assert.Equal(SchemaPackageOutcome.Success, mapped.Outcome);

        var renamed = await handler.Handle(new SaveArtifactCommand(id, mapped.Package!.Summary.PackageVersion,
            new SchemaArtifactChange(new SchemaDefinition("Statements", "Statement", [Leaf("StatementNumber")])), true, true), default);

        Assert.Equal(SchemaPackageOutcome.Success, renamed.Outcome);
        Assert.Equal(["Renamed: DocumentNumber to StatementNumber", "Removed: Total"], renamed.FieldChanges.Select(c => c.Describe()));
        Assert.Equal("Statements", renamed.SchemaName);
        var stored = (await repo.GetAsync(new PackageId(id)))!.Package;
        Assert.Equal(["StatementNumber"], stored.Mappings.Single().Entries.Select(e => e.SchemaField));
        Assert.Equal(["doc_no"], stored.Mappings.Single().Entries.Select(e => e.TargetField));
    }

    // ---- REST and SFTP -----------------------------------------------------------------------------------------

    private static JsonObject RulesOf(string config, string schema = "Invoice") =>
        JsonNode.Parse(JsonNode.Parse(config)!["fieldMappings"]!.GetValue<string>())![schema]!.AsObject();

    [Fact]
    public void Rest_sends_a_renamed_field_under_its_new_name_keeps_chosen_names_and_drops_rules_of_removed_fields()
    {
        var config = """{"url":"https://x","fieldMappings":"{\"Invoice\":{\"Vendor\":{\"exclude\":true},\"LineItems.Amount\":{\"name\":\"amt\"}}}"}""";
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.RESTWebhook, config, "invoice",
            [Renamed("InvoiceNumber", "InvoiceNo"), Renamed("LineItems", "Lines"), Removed("Vendor")]);

        Assert.True(result.Changed);
        var rules = RulesOf(result.ConfigJson);
        // Work item 0001: no old name is added; a name a person chose moves with the field.
        Assert.Null(rules["InvoiceNo"]);
        Assert.Equal("amt", rules["Lines.Amount"]!["name"]!.GetValue<string>());
        Assert.Null(rules["Lines"]);
        Assert.Null(rules["Vendor"]);
        Assert.Equal("https://x", JsonNode.Parse(result.ConfigJson)!["url"]!.GetValue<string>());
        Assert.Contains("InvoiceNumber renamed to InvoiceNo; new exports send it as \"InvoiceNo\".", result.Notes);
        Assert.Contains("Vendor is no longer sent.", result.Notes);

        // The new name is what the payload carries after the rename.
        var payload = new Dictionary<string, object?> { ["InvoiceNo"] = "A-1" };
        Assert.Equal("A-1", PayloadFieldMapper.Apply(payload, PayloadFieldMapper.Resolve(DestinationOperationsService.ParseConfig(result.ConfigJson), "Invoice"))["InvoiceNo"]);
    }

    [Fact]
    public void Sftp_without_any_mapping_stays_without_one_when_a_field_is_renamed()
    {
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SFTP, """{"host":"h"}""", "Invoice", [Renamed("Total", "GrandTotal")]);
        Assert.False(result.Changed);
        Assert.Contains("Total renamed to GrandTotal; new exports send it as \"GrandTotal\".", result.Notes);
        Assert.False(DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SFTP, """{"host":"h"}""", "Invoice", [new SchemaFieldChange(SchemaFieldChangeKind.Added, "X")]).Changed);
    }

    [Fact]
    public void An_old_name_added_by_an_earlier_version_stays()
    {
        var config = """{"fieldMappings":"{\"Invoice\":{\"InvoiceNo\":{\"name\":\"InvoiceNumber\"}}}"}""";
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.RESTWebhook, config, "Invoice", [Renamed("InvoiceNo", "Number")]);
        Assert.Equal("InvoiceNumber", RulesOf(result.ConfigJson)["Number"]!["name"]!.GetValue<string>());
    }

    // ---- Database ----------------------------------------------------------------------------------------------

    private static JsonObject MappingOf(string config, string schema = "Invoice") =>
        JsonNode.Parse(JsonNode.Parse(config)!["schemaMappings"]!.GetValue<string>())![schema]!.AsObject();

    private static Dictionary<string, string> Map(JsonObject entry, string key) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(entry[key]!.GetValue<string>())!;

    [Fact]
    public void Create_mode_keeps_writing_a_renamed_field_to_its_old_column()
    {
        var config = """{"server":"s","schemaMappings":"{\"Invoice\":{\"mode\":\"create\",\"table\":\"Invoices\",\"columnNames\":\"{\\\"Vendor\\\":\\\"VendorName\\\"}\",\"childTables\":\"{\\\"LineItems\\\":{\\\"table\\\":\\\"Invoices_Lines\\\",\\\"keyColumn\\\":\\\"InvoiceNo\\\",\\\"columnMap\\\":{\\\"Amount\\\":\\\"\\\"}}}\"}}"}""";
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SqlDatabase, config, "Invoice",
            [Renamed("InvoiceNumber", "InvoiceNo"), Renamed("Vendor", "Supplier"), Renamed("LineItems.Amount", "LineItems.LineTotal")]);

        var entry = MappingOf(result.ConfigJson);
        var names = Map(entry, "columnNames");
        Assert.Equal("InvoiceNumber", names["InvoiceNo"]);
        Assert.Equal("VendorName", names["Supplier"]);
        Assert.False(names.ContainsKey("Vendor"));
        var lines = JsonNode.Parse(entry["childTables"]!.GetValue<string>())!["LineItems"]!["columnMap"]!.AsObject();
        Assert.Equal("Amount", lines["LineTotal"]!.GetValue<string>());
        Assert.Null(lines["Amount"]);
        Assert.Contains("InvoiceNumber renamed to InvoiceNo; still written to column InvoiceNumber of Invoices.", result.Notes);
    }

    [Fact]
    public void Existing_mode_moves_the_column_map_and_a_removed_table_stops_its_child_table()
    {
        var config = """{"server":"s","schemaMappings":"{\"Invoice\":{\"mode\":\"existing\",\"table\":\"T\",\"linkField\":\"InvoiceNumber\",\"columnMap\":\"{\\\"InvoiceNumber\\\":\\\"INV_NO\\\"}\",\"childTables\":\"{\\\"LineItems\\\":{\\\"table\\\":\\\"T_Lines\\\",\\\"keyColumn\\\":\\\"K\\\",\\\"columnMap\\\":{\\\"Amount\\\":\\\"AMT\\\"}}}\"}}"}""";
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SqlDatabase, config, "Invoice",
            [Renamed("InvoiceNumber", "InvoiceNo"), Removed("LineItems")]);

        var entry = MappingOf(result.ConfigJson);
        Assert.Equal("INV_NO", Map(entry, "columnMap")["InvoiceNo"]);
        Assert.Equal("InvoiceNo", entry["linkField"]!.GetValue<string>());
        Assert.Null(JsonNode.Parse(entry["childTables"]!.GetValue<string>())!["LineItems"]);
        Assert.Contains("LineItems is removed; table T_Lines is no longer written.", result.Notes);
    }

    [Fact]
    public void A_schema_without_a_database_mapping_gets_one_that_pins_the_renamed_column()
    {
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SqlDatabase, """{"server":"s","schemaMappings":"{}"}""", "Invoice", [Renamed("Total", "GrandTotal")]);
        var entry = MappingOf(result.ConfigJson);
        Assert.Null(entry["mode"]);
        Assert.Equal("Invoice", entry["table"]!.GetValue<string>());
        Assert.Equal("Total", Map(entry, "columnMap")["GrandTotal"]);
    }

    private static string DbConfig(JsonObject entry) =>
        new JsonObject { ["server"] = "s", ["schemaMappings"] = new JsonObject { ["Invoice"] = entry }.ToJsonString() }.ToJsonString();

    [Fact]
    public void One_table_section_pins_a_renamed_field_in_the_column_map_unless_the_table_was_mapped_as_existing()
    {
        // A table Bold IDP creates: a renamed field keeps writing to its old column, chosen or derived.
        var created = DbConfig(new JsonObject { ["table"] = "Invoices", ["columnMap"] = """{"Vendor":"VendorName"}""" });
        var entry = MappingOf(DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SqlDatabase, created, "Invoice",
            [Renamed("Vendor", "Supplier"), Renamed("Total", "GrandTotal")]).ConfigJson);
        Assert.Equal("VendorName", Map(entry, "columnMap")["Supplier"]);
        Assert.Equal("Total", Map(entry, "columnMap")["GrandTotal"]);
        Assert.Null(entry["columnNames"]);

        // A table mapped as existing: a chosen column moves with the field; an unmapped field stays unmapped (no column is invented).
        var existing = DbConfig(new JsonObject { ["table"] = "Invoices", ["expectExisting"] = "true", ["columnMap"] = """{"Vendor":"VendorName"}""" });
        var result = DestinationSchemaReconciler.Reconcile(IntegrationDestinationType.SqlDatabase, existing, "Invoice", [Renamed("Vendor", "Supplier"), Renamed("Total", "GrandTotal")]);
        var map = Map(MappingOf(result.ConfigJson), "columnMap");
        Assert.Equal("VendorName", map["Supplier"]);
        Assert.False(map.ContainsKey("GrandTotal"));
        Assert.Contains("Total renamed to GrandTotal.", result.Notes);
    }

    // ---- export files ------------------------------------------------------------------------------------------

    private static Dictionary<string, object?> Payload() => new()
    {
        ["InvoiceNumber"] = "A-1",
        ["Payment"] = new Dictionary<string, object?> { ["Iban"] = "DE89" },
        ["LineItems"] = new List<object?>
        {
            new Dictionary<string, object?> { ["Description"] = "Pen", ["Amount"] = "3" },
            new Dictionary<string, object?> { ["Description"] = "Ink", ["Amount"] = "7.5" },
        },
    };

    [Fact]
    public void The_workbook_has_a_document_sheet_and_one_sheet_per_table()
    {
        var sheets = DocumentDataExport.Sheets(Payload());
        Assert.Equal(["Document", "LineItems"], sheets.Select(s => s.Name));
        Assert.Equal(["Field", "Value"], sheets[0].Rows[0]);
        Assert.Equal(["Payment.Iban", "DE89"], sheets[0].Rows[2]);
        Assert.Equal(["Description", "Amount"], sheets[1].Rows[0]);
        Assert.Equal(["Ink", "7.5"], sheets[1].Rows[2]);

        using var zip = new ZipArchive(new MemoryStream(XlsxWriter.Build(sheets)));
        Assert.Contains(zip.Entries, e => e.FullName == "xl/worksheets/sheet2.xml");
        using var reader = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
        var workbook = reader.ReadToEnd();
        Assert.Contains("name=\"Document\"", workbook);
        Assert.Contains("name=\"LineItems\"", workbook);
        Assert.Equal("AA", XlsxWriter.Column(26));
    }

    [Theory]
    [InlineData("json", "application/json")]
    [InlineData("xml", "application/xml")]
    [InlineData("csv", "text/csv")]
    [InlineData("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    public void Export_data_writes_each_format(string format, string contentType)
    {
        var payload = JsonNode.Parse("""{"InvoiceNumber":"A-1","LineItems":[{"Amount":"3"}]}""")!.AsObject();
        var file = DocumentDataExport.Write(payload, format, "invoice")!;
        Assert.Equal(contentType, file.ContentType);
        Assert.Equal($"invoice.{format}", file.FileName);
        Assert.NotEmpty(file.Content);
        Assert.Null(DocumentDataExport.Write(payload, "pdf", "invoice"));
    }
}
