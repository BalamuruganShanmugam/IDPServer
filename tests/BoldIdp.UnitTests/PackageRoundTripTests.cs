using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>M1-R1: every package contract must serialize, deserialize and compare equal using its own equality.</summary>
public sealed class PackageRoundTripTests
{
    private static readonly SystemSchemaPackageLibrary Library = new();
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private static T RoundTrip<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;

    public static IEnumerable<object[]> Packages() => Library.GetAll().Select(p => new object[] { p.DocumentType });

    private static SchemaPackage Pkg(string type) => Library.FindByDocumentType(type)!;

    // ---- Failing before remediation ----

    [Theory, MemberData(nameof(Packages))]
    public void SchemaPackage_RoundTrips_Equal(string type)
    {
        var p = Pkg(type);
        var back = RoundTrip(p);
        Assert.Equal(p, back);
        Assert.Equal(p.GetHashCode(), back.GetHashCode());
        Assert.Equal(p.Metadata, back.Metadata);
    }

    [Fact] public void PackageId_RoundTrips() { var v = new PackageId("system.invoice"); Assert.Equal(v, RoundTrip(v)); }
    [Fact] public void PackageVersion_RoundTrips() { var v = new PackageVersion("1.2.3"); Assert.Equal(v, RoundTrip(v)); }
    [Fact] public void SchemaVersion_RoundTrips() { var v = new SchemaVersion("1.0"); Assert.Equal(v, RoundTrip(v)); }

    [Fact]
    public void Id_And_Version_Keep_The_Value_Object_Json_Shape()
    {
        Assert.Equal("{\"value\":\"1.0.0\"}", JsonSerializer.Serialize(new PackageVersion("1.0.0"), Json));
        Assert.Equal("{\"value\":\"1.0\"}", JsonSerializer.Serialize(new SchemaVersion("1.0"), Json));
        Assert.Equal("{\"value\":\"x\"}", JsonSerializer.Serialize(new PackageId("x"), Json));
    }

    [Fact]
    public void Id_And_Version_Reject_Invalid_Json_Values()
    {
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<PackageVersion>("{\"value\":\"nope\"}", Json));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<SchemaVersion>("{\"value\":\"1\"}", Json));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<PackageId>("{\"value\":\"\"}", Json));
    }

    [Fact] public void PackageMetadata_RoundTrips() { var m = Pkg("Invoice").Metadata; Assert.Equal(m, RoundTrip(m)); }

    [Fact]
    public void SchemaMetadata_RoundTrips() { var m = Pkg("Invoice").ToSchemaMetadata(); Assert.Equal(m, RoundTrip(m)); }

    [Fact] public void SchemaDefinition_RoundTrips_Equal() { var s = Pkg("Invoice").Schema; var b = RoundTrip(s); Assert.Equal(s, b); Assert.Equal(s.GetHashCode(), b.GetHashCode()); }

    [Fact]
    public void FieldDefinition_With_Lists_RoundTrips_Equal()
    {
        var f = new FieldDefinition("Status", FieldDataType.String, true, new[] { "h1", "h2" }, "^[A-Z]+$", new[] { "OPEN", "CLOSED" }, 3);
        var b = RoundTrip(f);
        Assert.Equal(f, b);
        Assert.Equal(f.GetHashCode(), b.GetHashCode());
        Assert.Equal(new[] { "OPEN", "CLOSED" }, b.AllowedValues);
        Assert.Equal(new[] { "h1", "h2" }, b.Hints);
    }

    [Fact]
    public void FieldDefinition_Equality_Is_Order_Sensitive_And_Distinguishes_Null_From_Empty()
    {
        var a = new FieldDefinition("S", FieldDataType.String, false, new[] { "a", "b" }, null, new[] { "x", "y" }, 1);
        var reordered = new FieldDefinition("S", FieldDataType.String, false, new[] { "a", "b" }, null, new[] { "y", "x" }, 1);
        var noAllowed = new FieldDefinition("S", FieldDataType.String, false, new[] { "a", "b" }, null, null, 1);
        var emptyAllowed = new FieldDefinition("S", FieldDataType.String, false, new[] { "a", "b" }, null, Array.Empty<string>(), 1);
        Assert.NotEqual(a, reordered);
        Assert.NotEqual(noAllowed, emptyAllowed);
    }

    [Fact] public void ClassifierDefinition_RoundTrips_Equal() { var c = Pkg("Invoice").Classifier; var b = RoundTrip(c); Assert.Equal(c, b); Assert.Equal(c.GetHashCode(), b.GetHashCode()); }

    [Fact]
    public void ClassifierDefinition_Preserves_All_Collections()
    {
        var c = new ClassifierDefinition(
            new[] { new KeywordDefinition("invoice", 0.8), new KeywordDefinition("total") },
            new[] { @"INV-\d+", @"PO-\d+" }, new[] { "amount due", "bill to" }, 0.7,
            new[] { new ConfidenceRuleDefinition("boost", 0.1) }, new LlmEscalationDefinition(true, 0.4, "providerX"));
        var b = RoundTrip(c);
        Assert.Equal(c, b);
        Assert.Equal(c.RegexPatterns, b.RegexPatterns);
        Assert.Equal(c.ExamplePhrases, b.ExamplePhrases);
        Assert.Equal(c.Keywords, b.Keywords);
        Assert.Equal(c.ConfidenceRules, b.ConfidenceRules);
        Assert.Equal(c.LlmEscalation, b.LlmEscalation);
    }

    [Fact]
    public void ClassifierDefinition_Equality_Is_Order_Sensitive()
    {
        var a = new ClassifierDefinition(null, new[] { "a", "b" }, null, 0.5, null, null);
        var b = new ClassifierDefinition(null, new[] { "b", "a" }, null, 0.5, null, null);
        Assert.NotEqual(a, b);
    }

    [Fact] public void MappingDefinition_RoundTrips_Equal() { var m = Pkg("Invoice").Mappings[0]; var b = RoundTrip(m); Assert.Equal(m, b); Assert.Equal(m.GetHashCode(), b.GetHashCode()); }

    [Fact] public void TestDefinition_RoundTrips_Equal() { var t = Pkg("Invoice").Tests[0]; var b = RoundTrip(t); Assert.Equal(t, b); Assert.Equal(t.GetHashCode(), b.GetHashCode()); Assert.Equal(t.ExpectedFields, b.ExpectedFields); Assert.Equal(t.ExpectedJson, b.ExpectedJson); }

    [Fact]
    public void ValidationResult_And_Error_RoundTrip_Equal()
    {
        var e = new SchemaPackageValidationError(SchemaPackageValidationErrorCode.MalformedJson, "bad", "schema.json", SchemaPackageValidationCategory.Json, SchemaPackageValidationSeverity.Error);
        var r = new SchemaPackageValidationResult(new[] { e });
        var b = RoundTrip(r);
        Assert.Equal(e, RoundTrip(e));
        Assert.Equal(r, b);
        Assert.Equal(r.GetHashCode(), b.GetHashCode());
        Assert.False(b.IsValid);
    }

    [Fact]
    public void FactoryResult_RoundTrips_Equal()
    {
        var ok = new SchemaPackageFactoryResult(Pkg("Invoice"), SchemaPackageFactoryError.None);
        var fail = new SchemaPackageFactoryResult(null, SchemaPackageFactoryError.UnknownDocumentType);
        Assert.Equal(ok, RoundTrip(ok));
        Assert.Equal(fail, RoundTrip(fail));
        Assert.NotEqual(ok, fail);
    }

    [Fact]
    public void SchemaPackage_Equality_Detects_Differences()
    {
        var a = Pkg("Invoice");
        Assert.NotEqual(a, Pkg("Receipt"));
        Assert.False(a.Equals(null));
        Assert.True(a.Equals(a));
    }

    // ---- Characterization (expected to pass before remediation) ----

    [Fact] public void KeywordDefinition_RoundTrips() { var k = new KeywordDefinition("a", 0.5); Assert.Equal(k, RoundTrip(k)); }
    [Fact] public void ConfidenceRuleDefinition_RoundTrips() { var r = new ConfidenceRuleDefinition("r", -0.2); Assert.Equal(r, RoundTrip(r)); }
    [Fact] public void LlmEscalationDefinition_RoundTrips() { var l = new LlmEscalationDefinition(true, 0.4, "p"); Assert.Equal(l, RoundTrip(l)); }
    [Fact] public void MappingEntryDefinition_RoundTrips() { var m = new MappingEntryDefinition("A", "B", MappingTransform.DateIso, true); Assert.Equal(m, RoundTrip(m)); }
    [Fact] public void SchemaSource_RoundTrips() { foreach (var s in Enum.GetValues<SchemaSource>()) Assert.Equal(s, RoundTrip(s)); }

    [Fact]
    public void SchemaDocumentation_Json_And_Markdown_RoundTrip_Equal()
    {
        var d = Pkg("Invoice").Documentation;
        Assert.Equal(d, RoundTrip(d));
        Assert.Equal(d, SchemaDocumentation.FromMarkdown(d.ToMarkdown()));
    }
}
