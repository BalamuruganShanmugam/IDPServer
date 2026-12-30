using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ClassifierDtoTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static ClassifierDto Dto(string json) => JsonSerializer.Deserialize<ClassifierDto>(json, Web)!;

    [Fact]
    public void Full_Contract_Maps_Without_Loss()
    {
        var (c, errors) = ClassifierDtoMapper.ToDefinition(Dto("""
            {"keywords":[{"term":"invoice","weight":0.8}],"regexPatterns":["INV-\\d+"],"examplePhrases":["Invoice date"],
             "threshold":0.6,"confidenceRules":[{"name":"boost","weight":0.2}],"llmEscalation":{"enabled":true,"threshold":0.4,"provider":"azure-openai"}}
            """));
        Assert.Empty(errors);
        Assert.Equal("invoice", Assert.Single(c!.Keywords).Term);
        Assert.Equal(@"INV-\d+", Assert.Single(c.RegexPatterns));
        Assert.Equal("Invoice date", Assert.Single(c.ExamplePhrases));
        Assert.Equal(0.6, c.Threshold);
        Assert.Equal("boost", Assert.Single(c.ConfidenceRules).Name);
        Assert.True(c.LlmEscalation.Enabled);
        Assert.Equal("azure-openai", c.LlmEscalation.Provider);
    }

    [Fact]
    public void Empty_Payload_Reads_As_Defaults()
    {
        var (c, errors) = ClassifierDtoMapper.ToDefinition(Dto("{}"));
        Assert.Empty(errors);
        Assert.Equal(0.5, c!.Threshold);
        Assert.Empty(c.Keywords);
        Assert.False(c.LlmEscalation.Enabled);
    }

    [Theory]
    [InlineData("""{"keywords":[{"term":" "}]}""", "Keywords must not be null or empty")]
    [InlineData("""{"keywords":[null]}""", "Keywords must not be null or empty")]
    [InlineData("""{"keywords":[{"term":"a"},{"term":"A"}]}""", "Duplicate keyword")]
    [InlineData("""{"regexPatterns":["("]}""", "Invalid regex pattern")]
    [InlineData("""{"regexPatterns":["a","a"]}""", "Duplicate regex pattern")]
    [InlineData("""{"examplePhrases":["x","X"]}""", "Duplicate example phrase")]
    [InlineData("""{"threshold":2}""", "Threshold must be between")]
    [InlineData("""{"threshold":-0.1}""", "Threshold must be between")]
    [InlineData("""{"confidenceRules":[{"name":"","weight":0.1}]}""", "Confidence rules need a name")]
    [InlineData("""{"confidenceRules":[{"name":"a","weight":5}]}""", "weight must be between")]
    [InlineData("""{"confidenceRules":[{"name":"a","weight":0.1},{"name":"A","weight":0.1}]}""", "Duplicate confidence rule")]
    [InlineData("""{"llmEscalation":{"enabled":true,"threshold":0.5,"provider":null}}""", "provider is required")]
    [InlineData("""{"llmEscalation":{"enabled":true,"threshold":0.5,"provider":"bad provider!"}}""", "not supported")]
    [InlineData("""{"llmEscalation":{"enabled":false,"threshold":3,"provider":null}}""", "LLM escalation threshold")]
    public void Bad_Content_Is_Reported_Not_Thrown(string json, string expected)
    {
        var (c, errors) = ClassifierDtoMapper.ToDefinition(Dto(json));
        Assert.Null(c);
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Domain_Json_Round_Trips_Through_The_Dto()
    {
        var original = new ClassifierDefinition([new KeywordDefinition("a", 0.5)], [@"\d+"], ["p"], 0.7, [new ConfidenceRuleDefinition("r", 0.1)], LlmEscalationDefinition.Disabled);
        var dto = JsonSerializer.Deserialize<ClassifierDto>(JsonSerializer.Serialize(original, Web), Web)!;
        Assert.Equal(original, ClassifierDtoMapper.ToDefinition(dto).Classifier);
    }

    [Fact]
    public void Removed_NeverSendToAi_In_Saved_Json_Is_Ignored_And_Not_Written_Back()
    {
        const string saved = """{"keywords":[{"term":"a"}],"threshold":0.7,"autoAssignSchema":false,"neverSendToAi":true}""";
        var stored = JsonSerializer.Deserialize<ClassifierDefinition>(saved, Web)!;
        var (fromDto, errors) = ClassifierDtoMapper.ToDefinition(Dto(saved));

        Assert.Empty(errors);
        Assert.Equal(stored, fromDto);
        Assert.False(stored.AutoAssignSchema);
        Assert.DoesNotContain("neverSendToAi", JsonSerializer.Serialize(stored, Web), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Prebuilt_Packages_Carry_Classifier_Defaults()
    {
        var lib = new SystemSchemaPackageLibrary();
        var invoice = lib.FindByDocumentType("Invoice")!.Classifier;
        Assert.Contains(invoice.Keywords, k => k.Term == "amount due");
        Assert.Contains(@"INV-\d+", invoice.RegexPatterns);
        Assert.Contains("Please remit payment within 30 days", invoice.ExamplePhrases);
        Assert.Contains("statement period", lib.FindByDocumentType("Bank Statement")!.Classifier.ExamplePhrases);
        Assert.Contains("id number", lib.FindByDocumentType("ID Card")!.Classifier.ExamplePhrases);
        foreach (var p in lib.GetAll().Where(p => p.DocumentType != "Unknown"))   // the fallback classifier is intentionally empty
            Assert.Empty(ClassifierDefinitionChecks.Check(p.Classifier));
    }
}
