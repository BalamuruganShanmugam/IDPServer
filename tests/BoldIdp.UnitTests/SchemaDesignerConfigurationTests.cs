using System.Text.Json;
using BoldIdp.Application.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaDesignerConfigurationTests
{
    private static readonly JsonSerializerOptions Web = JsonSerializerOptions.Web;
    private static SchemaPackage Invoice() => new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

    private static SchemaPackage Apply(SchemaPackage p, SchemaDesignerConfigurationDto dto) =>
        SchemaDesignerConfigurationMapper.Apply(p, p.Metadata, dto);

    [Fact]
    public void Classifier_Settings_Survive_Json_Round_Trip()
    {
        var c = new ClassifierDefinition([new KeywordDefinition("invoice")], [], [], 0.7, [], LlmEscalationDefinition.Disabled, null, false,
            [new ClassificationFieldDefinition("AccountNumber", true, ClassificationWeight.High)]);
        var back = JsonSerializer.Deserialize<ClassifierDefinition>(JsonSerializer.Serialize(c, Web), Web)!;
        Assert.Equal(c, back);
        Assert.Equal(70, back.MinimumMatchScore);
        Assert.False(back.AutoAssignSchema);
        Assert.Equal(ClassificationWeight.High, Assert.Single(back.ClassificationFields).Weight);
        Assert.Contains("\"weight\":\"High\"", JsonSerializer.Serialize(c, Web));
    }

    [Fact]
    public void Old_Classifier_Json_Gets_Defaults()
    {
        var back = JsonSerializer.Deserialize<ClassifierDefinition>("{\"keywords\":[{\"term\":\"a\"}],\"threshold\":0.6,\"llmEscalation\":{\"enabled\":false,\"threshold\":0}}", Web)!;
        Assert.True(back.AutoAssignSchema);
        Assert.Empty(back.ClassificationFields);
        Assert.Equal(60, back.MinimumMatchScore);
    }

    [Fact]
    public void Minimum_Match_Score_Is_The_Threshold_As_A_Percentage()
    {
        var (c, errors) = ClassifierDtoMapper.ToDefinition(new ClassifierDto([new KeywordDto("x", null)], null, null, 0.2, null, null, 85));
        Assert.Empty(errors);
        Assert.Equal(0.85, c!.Threshold, 5);
        Assert.NotEmpty(ClassifierDtoMapper.ToDefinition(new ClassifierDto([new KeywordDto("x", null)], null, null, null, null, null, 101)).Errors);
    }

    [Theory]
    [InlineData("High")]
    [InlineData("medium")]
    [InlineData("LOW")]
    public void Weights_Are_Case_Insensitive(string weight)
    {
        var (c, errors) = ClassifierDtoMapper.ToDefinition(new ClassifierDto(null, null, null, null, null, null, 70, true, [new ClassificationFieldDto("InvoiceNumber", true, weight)]));
        Assert.Empty(errors);
        Assert.Single(c!.ClassificationFields);
    }

    [Fact]
    public void Invalid_Weight_And_Duplicate_Field_Are_Reported()
    {
        var (_, errors) = ClassifierDtoMapper.ToDefinition(new ClassifierDto(null, null, null, null, null, null, 70, true,
            [new ClassificationFieldDto("A", true, "Huge"), new ClassificationFieldDto("B", true, "High"), new ClassificationFieldDto("b", true, "Low")]));
        Assert.Contains(errors, e => e.Contains("High, Medium or Low"));
        Assert.Contains(errors, e => e.Contains("Duplicate classification field"));
    }

    [Fact]
    public void Unknown_Classification_Field_Is_Rejected_By_The_Combined_Save()
    {
        var dto = new SchemaDesignerConfigurationDto(
            new DesignerClassifierDto(70, true, [new ClassificationFieldDto("NoSuchField", true, "High")]), null, null);
        var ex = Assert.Throws<ArgumentException>(() => Apply(Invoice(), dto));
        Assert.Contains("NoSuchField", ex.Message);
    }

    [Fact]
    public void Combined_Save_Applies_All_Three_Parts_And_Reads_Back()
    {
        var dto = new SchemaDesignerConfigurationDto(
            new DesignerClassifierDto(75, false, [new ClassificationFieldDto("InvoiceNumber", true, "High")]),
            new DesignerValidationDto(
                [new ValidationRuleDefinition("inv-regex", "Invoice format", null, "InvoiceNumber", ValidationRuleType.Pattern,
                    new Dictionary<string, JsonElement> { ["pattern"] = JsonSerializer.SerializeToElement("^INV-\\d+$") }, null, true, ValidationSeverity.Error, 90)],
                new ReviewSettingsDefinition(true, true)),
            new DesignerExportMappingDto("CustomApi", new DesignerApiConfigurationDto("https://erp.example.com/api/invoices", "PUT"),
                [new DesignerFieldMappingDto("InvoiceNumber", "invoiceNo", "Trim", true, "N/A")]));

        var saved = Apply(Invoice(), dto);
        var read = SchemaDesignerConfigurationMapper.ToDto(saved);

        Assert.Equal(75, read.Classifier!.MinimumMatchScore);
        Assert.False(read.Classifier.AutoAssignSchema);
        Assert.Equal("High", Assert.Single(read.Classifier.ClassificationFields).Weight);
        Assert.Equal(90, Assert.Single(read.Validation!.Rules).MinimumConfidence);
        Assert.True(read.Validation.ReviewSettings.BlockExportOnValidationFailure);
        Assert.Equal("PUT", read.ExportMapping!.ApiConfiguration!.HttpMethod);
        var m = Assert.Single(read.ExportMapping.Mappings!);
        Assert.Equal(("InvoiceNumber", "invoiceNo", "Trim", true, "N/A"), (m.SchemaFieldName, m.ApiFieldName, m.Transform, m.Required, m.DefaultValue));
        Assert.Contains(saved.Mappings, x => x.Destination == MappingDestination.SAP);

        // Whole-package equality is already broken upstream (documentation does not round-trip), so compare the designer parts.
        var again = JsonSerializer.Deserialize<SchemaPackage>(JsonSerializer.Serialize(saved, Web), Web)!;
        Assert.Equal(saved.Classifier, again.Classifier);
        Assert.Equal(saved.Mappings, again.Mappings);
        Assert.Equal(saved.ValidationRules.Select(r => (r.Id, r.FieldName, r.MinimumConfidence)), again.ValidationRules.Select(r => (r.Id, r.FieldName, r.MinimumConfidence)));
        Assert.Equal(saved.ReviewSettings, again.ReviewSettings);
    }

    [Fact]
    public void Omitted_Parts_Are_Left_Unchanged()
    {
        var p = Invoice();
        var saved = Apply(p, new SchemaDesignerConfigurationDto(null, null, null));
        Assert.Equal(p, saved);
    }

    [Theory]
    [InlineData("http://erp.example.com/x")]
    [InlineData("ftp://erp.example.com/x")]
    [InlineData("https://user:pw@erp.example.com/x")]
    [InlineData("not a url")]
    public void Endpoint_Must_Be_An_Https_Url_Without_Credentials(string url)
    {
        var dto = new SchemaDesignerConfigurationDto(null, null, new DesignerExportMappingDto("CustomApi", new DesignerApiConfigurationDto(url, "POST"), []));
        Assert.Throws<ArgumentException>(() => Apply(Invoice(), dto));
    }

    [Fact]
    public void Bad_Method_Transform_And_Field_Are_Rejected()
    {
        Assert.Throws<ArgumentException>(() => Apply(Invoice(), new(null, null, new("CustomApi", new("https://a.example.com", "DELETE"), []))));
        Assert.Throws<ArgumentException>(() => Apply(Invoice(), new(null, null, new("CustomApi", new("https://a.example.com", "POST"), [new("InvoiceNumber", "x", "Explode", false, null)]))));
        Assert.Throws<ArgumentException>(() => Apply(Invoice(), new(null, null, new("CustomApi", new("https://a.example.com", "POST"), [new("Nope", "x", "None", false, null)]))));
        Assert.Throws<ArgumentException>(() => Apply(Invoice(), new(null, null, new("Sap", null, []))));
    }

    [Fact]
    public void Number_Transform_And_All_Expected_Transform_Names_Exist()
    {
        foreach (var name in new[] { "None", "DateISO", "Number", "Currency", "Uppercase", "Lowercase", "Trim" })
        {
            var dto = new SchemaDesignerConfigurationDto(null, null, new("CustomApi", new("https://a.example.com", "POST"), [new("InvoiceNumber", "x", name, false, null)]));
            Assert.Single(Apply(Invoice(), dto).Mappings, x => x.Destination == MappingDestination.CustomApi);
        }
    }

    [Fact]
    public void Validation_Reads_Both_The_Old_Array_And_The_New_Object()
    {
        var rule = "{\"id\":\"r1\",\"name\":\"n\",\"fieldName\":\"InvoiceNumber\",\"ruleType\":\"required\",\"parameters\":{}}";
        var old = ValidationArtifactDefinition.Parse(JsonDocument.Parse("[" + rule + "]").RootElement, Web);
        Assert.Single(old.Rules);
        Assert.Equal(ReviewSettingsDefinition.Default, old.ReviewSettings);

        var current = ValidationArtifactDefinition.Parse(JsonDocument.Parse("{\"rules\":[" + rule + "],\"reviewSettings\":{\"requireManualReview\":true,\"highlightFailedFields\":true}}").RootElement, Web);
        Assert.Single(current.Rules);
        // requireManualReview was removed; a file or stored schema that still has it is read and the value is ignored.
        Assert.Equal(new ReviewSettingsDefinition(true, false), current.ReviewSettings);
    }

    [Fact]
    public void Validation_Save_Keeps_Review_Settings_When_An_Old_Array_Is_Sent()
    {
        var p = Invoice().WithReviewSettings(new ReviewSettingsDefinition(false, true));
        var saved = new ValidationDocumentArtifactChange(JsonDocument.Parse("[]").RootElement);
        var result = saved.GetType().GetMethod("Apply", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(saved, [p, p.Metadata]) as SchemaPackage;
        Assert.True(result!.ReviewSettings.BlockExportOnValidationFailure);
    }

    [Theory]
    [InlineData(ValidationRuleType.List, "{\"values\":[\"A\",\"B\"]}", true)]
    [InlineData(ValidationRuleType.List, "{}", false)]
    [InlineData(ValidationRuleType.Date, "{}", true)]
    public void New_Rule_Types_Are_Checked(ValidationRuleType type, string parameters, bool valid)
    {
        var rule = new ValidationRuleDefinition("r1", "n", null, "InvoiceNumber", type,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(parameters), null);
        Assert.Equal(valid, ValidationRuleDefinitionChecks.Check(rule, Invoice().Schema.Fields).Count == 0);
    }

    [Fact]
    public void Minimum_Confidence_Must_Be_0_To_100()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ValidationRuleDefinition("r1", "n", null, "F", ValidationRuleType.Required, null, null, true, ValidationSeverity.Error, 101));
    }

    [Fact]
    public void Existing_Edits_Keep_The_New_Settings()
    {
        var p = Invoice();
        var withFields = Apply(p, new(new DesignerClassifierDto(70, false, [new ClassificationFieldDto("InvoiceNumber", true, "High")]), null, null));
        var edited = new AddClassifierKeywordArtifactChange(new AddKeywordRequest(new KeywordDefinition("extra")));
        var result = (SchemaPackage)edited.GetType().GetMethod("Apply", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(edited, [withFields, withFields.Metadata])!;
        Assert.False(result.Classifier.AutoAssignSchema);
        Assert.Single(result.Classifier.ClassificationFields);
    }

    private sealed class Clock : TimeProvider { }

    [Fact]
    public void Engine_Counts_Extracted_Classification_Fields_And_Honours_AutoAssign()
    {
        var weakKeyword = new KeywordDefinition("zzz-unmatched", 0.8);
        SchemaPackage Pkg(bool auto) => Invoice() is var inv
            ? new SchemaPackage(inv.Metadata, inv.DocumentType, inv.SchemaName,
                new SchemaDefinition(inv.SchemaName, inv.DocumentType, [new FieldDefinition("InvoiceNumber", FieldDataType.String, false, null, 1, "Invoice Number"), new FieldDefinition("VendorName", FieldDataType.String, false, null, 2, "Vendor Name")]),
                new ClassifierDefinition([weakKeyword], [], [], 0.5, [], LlmEscalationDefinition.Disabled, null, auto,
                    [new ClassificationFieldDefinition("InvoiceNumber", true, ClassificationWeight.High), new ClassificationFieldDefinition("VendorName", true, ClassificationWeight.High)]),
                inv.Documentation)
            : throw new InvalidOperationException();

        var doc = new NormalizedExtractionResult("", [new NormalizedField("Invoice Number", "INV-1", 0.9m), new NormalizedField("VendorName", "Acme", 0.9m)], null, null, null);

        var assigned = new RuleBasedClassificationEngine(new FixedSource(Pkg(true)), Options.Create(new ClassificationOptions { MinConfidence = 0.5 }), new Clock()).Classify(doc);
        Assert.Equal("Invoice", assigned.DocumentType);
        Assert.Equal(Invoice().SchemaName, assigned.MatchedSchema);

        var manual = new RuleBasedClassificationEngine(new FixedSource(Pkg(false)), Options.Create(new ClassificationOptions { MinConfidence = 0.5 }), new Clock()).Classify(doc);
        Assert.Equal("Invoice", manual.DocumentType);
        Assert.NotEqual(Invoice().SchemaName, manual.MatchedSchema);

        var disabled = new RuleBasedClassificationEngine(new FixedSource(new SchemaPackage(Pkg(true).Metadata, "Invoice", Invoice().SchemaName, Pkg(true).Schema,
            new ClassifierDefinition([weakKeyword], [], [], 0.5, [], LlmEscalationDefinition.Disabled, null, true, [new ClassificationFieldDefinition("InvoiceNumber", false, ClassificationWeight.High)]),
            Invoice().Documentation)), Options.Create(new ClassificationOptions { MinConfidence = 0.5 }), new Clock()).Classify(doc);
        // Schema field names count even when the classification field is unticked.
        Assert.Equal("Invoice", disabled.DocumentType);
    }

    [Fact]
    public void Engine_Picks_The_Schema_Whose_Field_Names_Match_Among_Same_Type_Packages()
    {
        var inv = Invoice();
        SchemaPackage Custom(string name, string field) => new(
            inv.Metadata with { Source = SchemaSource.TenantDefined, Enabled = true },
            inv.DocumentType, name, new SchemaDefinition(name, inv.DocumentType, [new FieldDefinition(field, FieldDataType.String, false, null, 1, field)]),
            new ClassifierDefinition([new KeywordDefinition("zzz-unmatched")], [], [], 0.5, [], LlmEscalationDefinition.Disabled), inv.Documentation);
        var a = Custom("Custom Alpha", "PurchaseOrderRef");
        var b = Custom("Custom Beta", "ContractCode");
        var doc = new NormalizedExtractionResult("", [new NormalizedField("Contract Code", "C-9", 0.9m)], null, null, null);

        var result = new RuleBasedClassificationEngine(new ListSource(a, b), Options.Create(new ClassificationOptions { MinConfidence = 0.5 }), new Clock()).Classify(doc);

        Assert.Equal(inv.DocumentType, result.DocumentType);
        Assert.Equal("Custom Beta", result.MatchedSchema);
    }

    private sealed class ListSource(params SchemaPackage[] packages) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => packages;
        public SchemaPackage? FindByDocumentType(string documentType) => packages.FirstOrDefault(p => string.Equals(p.DocumentType, documentType, StringComparison.OrdinalIgnoreCase));
        public SchemaPackage? FindBySchemaName(string schemaName) => packages.FirstOrDefault(p => string.Equals(p.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FixedSource(SchemaPackage package) : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [package];
        public SchemaPackage? FindByDocumentType(string documentType) => string.Equals(package.DocumentType, documentType, StringComparison.OrdinalIgnoreCase) ? package : null;
        public SchemaPackage? FindBySchemaName(string schemaName) => string.Equals(package.SchemaName, schemaName, StringComparison.OrdinalIgnoreCase) ? package : null;
    }
}
