using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class TestDefinitionTests
{
    private static TestDefinition Full() => new("invoice-1.pdf", "Invoice", "Invoice Processing",
        new[] { "InvoiceNumber", "TotalAmount" }, "{\"InvoiceNumber\":\"INV-1\"}",
        "invoice-1", "Invoice 1", "happy path", 0.9, new[] { "smoke" }, true);

    private static SchemaPackage Pkg(params TestDefinition[] tests) => new(
        new PackageMetadata(new PackageId("invoice"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"),
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SchemaSource.System, true),
        "Invoice", "Invoice Processing",
        new SchemaDefinition("Invoice Processing", "Invoice", new[]
        {
            new FieldDefinition("InvoiceNumber", FieldDataType.String, true, null, null, null, 1),
            new FieldDefinition("TotalAmount", FieldDataType.Currency, true, null, null, null, 2)
        }),
        new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), null, tests);

    [Fact]
    public void Holds_All_Attributes()
    {
        var t = Full();
        Assert.Equal("invoice-1.pdf", t.SampleFile);
        Assert.Equal("Invoice", t.ExpectedClassification);
        Assert.Equal("Invoice Processing", t.ExpectedSchema);
        Assert.Equal(2, t.ExpectedFields.Count);
        Assert.Contains("INV-1", t.ExpectedJson);
        Assert.Equal("invoice-1", t.Id);
        Assert.Equal("Invoice 1", t.Name);
        Assert.Equal("happy path", t.Description);
        Assert.Equal(0.9, t.ExpectedConfidence);
        Assert.Single(t.Tags);
        Assert.True(t.Enabled);
    }

    [Fact]
    public void Optional_Values_Default()
    {
        var t = new TestDefinition("a.pdf", "Invoice", "S", null, null);
        Assert.Empty(t.ExpectedFields);
        Assert.Null(t.ExpectedJson);
        Assert.Equal("a.pdf", t.Id);
        Assert.Equal("a.pdf", t.Name);
        Assert.Equal(string.Empty, t.Description);
        Assert.Null(t.ExpectedConfidence);
        Assert.Empty(t.Tags);
        Assert.True(t.Enabled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../a.pdf")]
    [InlineData("dir/a.pdf")]
    [InlineData("dir\\a.pdf")]
    [InlineData("data:application/pdf;base64,AAAA")]
    public void Invalid_SampleFile_Rejected(string? file) =>
        Assert.ThrowsAny<ArgumentException>(() => new TestDefinition(file!, "Invoice", "S", null, null));

    [Fact]
    public void Embedded_Content_Rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new TestDefinition(new string('a', 300), "Invoice", "S", null, null));
        Assert.ThrowsAny<ArgumentException>(() => new TestDefinition("a.pdf", "Invoice", "S", null, new string(' ', TestDefinition.MaxExpectedJsonLength + 1)));
    }

    [Theory]
    [InlineData("", "S")]
    [InlineData("Invoice", " ")]
    public void Blank_Expectations_Rejected(string c, string s) =>
        Assert.Throws<ArgumentException>(() => new TestDefinition("a.pdf", c, s, null, null));

    [Fact]
    public void Blank_ExpectedField_Rejected() =>
        Assert.Throws<ArgumentException>(() => new TestDefinition("a.pdf", "Invoice", "S", new[] { "A", " " }, null));

    [Fact]
    public void Malformed_ExpectedJson_Rejected() =>
        Assert.Throws<ArgumentException>(() => new TestDefinition("a.pdf", "Invoice", "S", null, "{bad"));

    [Fact]
    public void Invalid_Confidence_Rejected() =>
        Assert.Throws<ArgumentException>(() => new TestDefinition("a.pdf", "Invoice", "S", null, null, expectedConfidence: 1.1));

    [Fact]
    public void ExpectedFields_Are_Copied()
    {
        var list = new List<string> { "InvoiceNumber" };
        var t = new TestDefinition("a.pdf", "Invoice", "S", list, null);
        list.Add("X");
        Assert.Single(t.ExpectedFields);
    }

    [Fact]
    public void Matching_Test_Has_No_Errors() =>
        Assert.Empty(TestDefinitionChecks.CheckReferences(Full(), Pkg()));

    [Fact]
    public void Mismatched_Classification_And_Schema_Detected()
    {
        var t = new TestDefinition("a.pdf", "Receipt", "Other", null, null);
        Assert.Equal(2, TestDefinitionChecks.CheckReferences(t, Pkg()).Count);
    }

    [Fact]
    public void Missing_Schema_Field_Detected()
    {
        var t = new TestDefinition("a.pdf", "invoice", "invoice processing", new[] { "invoicenumber", "Nope" }, null);
        var errors = TestDefinitionChecks.CheckReferences(t, Pkg());
        Assert.Equal("Expected field not in schema: Nope", Assert.Single(errors));
    }

    [Fact]
    public void Json_RoundTrip_Preserves_Test()
    {
        var json = JsonSerializer.Serialize(Full(), JsonSerializerOptions.Web);
        Assert.Contains("\"sampleFile\"", json);
        var back = JsonSerializer.Deserialize<TestDefinition>(json, JsonSerializerOptions.Web)!;
        var expected = Full();
        Assert.Equal(expected.SampleFile, back.SampleFile);
        Assert.Equal(expected.ExpectedClassification, back.ExpectedClassification);
        Assert.Equal(expected.ExpectedSchema, back.ExpectedSchema);
        Assert.Equal(expected.ExpectedFields, back.ExpectedFields);
        Assert.Equal(expected.ExpectedJson, back.ExpectedJson);
        Assert.Equal(expected.Id, back.Id);
        Assert.Equal(expected.Name, back.Name);
        Assert.Equal(expected.Description, back.Description);
        Assert.Equal(expected.ExpectedConfidence, back.ExpectedConfidence);
        Assert.Equal(expected.Tags, back.Tags);
        Assert.Equal(expected.Enabled, back.Enabled);
    }

    [Fact]
    public void Package_Owns_Test()
    {
        var t = Full();
        Assert.Same(t, Assert.Single(Pkg(t).Tests));
    }
}
