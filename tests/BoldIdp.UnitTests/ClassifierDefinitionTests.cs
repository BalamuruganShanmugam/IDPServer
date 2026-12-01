using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ClassifierDefinitionTests
{
    private static ClassifierDefinition Full() => new(
        new[] { new KeywordDefinition("invoice", 0.9), new KeywordDefinition("total") },
        new[] { @"INV-\d+" },
        new[] { "amount due" },
        0.7,
        new[] { new ConfidenceRuleDefinition("headerBoost", 0.1) },
        new LlmEscalationDefinition(true, 0.4, "providerX"));

    [Fact]
    public void Holds_All_Attributes()
    {
        var c = Full();
        Assert.Equal(2, c.Keywords.Count);
        Assert.Equal(0.9, c.Keywords[0].Weight);
        Assert.Null(c.Keywords[1].Weight);
        Assert.Equal(@"INV-\d+", Assert.Single(c.RegexPatterns));
        Assert.Equal("amount due", Assert.Single(c.ExamplePhrases));
        Assert.Equal(0.7, c.Threshold);
        Assert.Equal("headerBoost", Assert.Single(c.ConfidenceRules).Name);
        Assert.True(c.LlmEscalation.Enabled);
        Assert.Equal("providerX", c.LlmEscalation.Provider);
    }

    [Fact]
    public void Llm_Escalation_Defaults_To_Disabled()
    {
        var c = new ClassifierDefinition(null, null, null, 0.5, null, null);
        Assert.False(c.LlmEscalation.Enabled);
        Assert.Empty(c.Keywords);
        Assert.Empty(c.RegexPatterns);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void Invalid_Threshold_Is_Rejected(double t)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClassifierDefinition(null, null, null, t, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LlmEscalationDefinition(false, t, null));
    }

    [Fact]
    public void Boundary_Thresholds_Are_Accepted()
    {
        _ = new ClassifierDefinition(null, null, null, 0.0, null, null);
        _ = new ClassifierDefinition(null, null, null, 1.0, null, null);
    }

    [Fact]
    public void Enabled_Escalation_Requires_Provider()
    {
        Assert.Throws<ArgumentException>(() => new LlmEscalationDefinition(true, 0.5, " "));
        Assert.Throws<ArgumentException>(() => new LlmEscalationDefinition(true, 0.5, null));
    }

    [Fact]
    public void Null_Items_And_Blank_Terms_Are_Rejected()
    {
        Assert.Throws<ArgumentException>(() => new ClassifierDefinition(new KeywordDefinition[] { null! }, null, null, 0.5, null, null));
        Assert.Throws<ArgumentException>(() => new KeywordDefinition(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KeywordDefinition("a", 1.5));
        Assert.Throws<ArgumentException>(() => new ConfidenceRuleDefinition("", 0.1));
    }

    [Fact]
    public void Collections_Are_Copied()
    {
        var list = new List<string> { "a" };
        var c = new ClassifierDefinition(null, list, null, 0.5, null, null);
        list.Add("b");
        Assert.Single(c.RegexPatterns);
    }

    [Theory]
    [InlineData(0.70, 0.5, 0.70)]
    [InlineData(0.50, 0.5, 0.50)]
    [InlineData(0.30, 0.5, 0.5)]
    public void Effective_Threshold_Is_Max_Of_Package_And_Floor(double pkg, double floor, double expected)
        => Assert.Equal(expected, ClassifierDefinitionChecks.EffectiveThreshold(pkg, floor));

    [Fact]
    public void Invalid_Regex_Is_Reported()
    {
        var c = new ClassifierDefinition(null, new[] { "([", @"\d+" }, null, 0.5, null, null);
        Assert.Single(ClassifierDefinitionChecks.Check(c));
        Assert.Empty(ClassifierDefinitionChecks.Check(Full()));
    }

    [Fact]
    public void Json_RoundTrip_Preserves_Contract()
    {
        var c = Full();
        var json = JsonSerializer.Serialize(c, JsonSerializerOptions.Web);
        Assert.Contains("\"llmEscalation\"", json);
        Assert.Contains("\"regexPatterns\"", json);
        var back = JsonSerializer.Deserialize<ClassifierDefinition>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(c.Threshold, back.Threshold);
        Assert.Equal(c.Keywords, back.Keywords);
        Assert.Equal(c.RegexPatterns, back.RegexPatterns);
        Assert.Equal(c.LlmEscalation, back.LlmEscalation);
        Assert.Equal(c.ConfidenceRules, back.ConfidenceRules);
    }

    [Fact]
    public void Package_Owns_Classifier()
    {
        var c = Full();
        Assert.Same(c, new SchemaPackage(
            new PackageMetadata(new PackageId("p"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
            "Invoice", "Invoice Processing",
            new SchemaDefinition("Invoice Processing", "Invoice", Array.Empty<FieldDefinition>()),
            c, new SchemaDocumentation(), Array.Empty<MappingDefinition>(), Array.Empty<TestDefinition>()).Classifier);
    }
}
