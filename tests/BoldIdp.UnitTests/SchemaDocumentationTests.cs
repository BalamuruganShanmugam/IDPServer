using System.Text.Json;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaDocumentationTests
{
    private static SchemaDocumentation Full() => new("biz", "schema", "field\n\nmore", "v1", "erp", "migrate", "none");

    [Fact]
    public void Holds_All_Sections()
    {
        var d = Full();
        Assert.Equal("biz", d.BusinessDescription);
        Assert.Equal("schema", d.SchemaDescription);
        Assert.Equal("field\n\nmore", d.FieldNotes);
        Assert.Equal("v1", d.VersionNotes);
        Assert.Equal("erp", d.ErpNotes);
        Assert.Equal("migrate", d.MigrationNotes);
        Assert.Equal("none", d.KnownIssues);
    }

    [Fact]
    public void Empty_Document_Has_All_Sections_Empty()
    {
        var d = new SchemaDocumentation();
        Assert.All(new[] { d.BusinessDescription, d.SchemaDescription, d.FieldNotes, d.VersionNotes, d.ErpNotes, d.MigrationNotes, d.KnownIssues }, Assert.Empty);
        var md = d.ToMarkdown();
        foreach (var h in new[] { "Business Description", "Schema Description", "Field Notes", "Version Notes", "ERP Notes", "Migration Notes", "Known Issues" })
            Assert.Contains("## " + h + "\n", md);
    }

    [Fact]
    public void Renders_Sections_In_Fixed_Order()
    {
        var md = Full().ToMarkdown();
        Assert.StartsWith("## Business Description\n\nbiz\n\n## Schema Description", md);
        Assert.True(md.IndexOf("## ERP Notes") < md.IndexOf("## Known Issues"));
    }

    [Fact]
    public void Markdown_RoundTrip_Is_Stable()
    {
        var d = Full();
        var back = SchemaDocumentation.FromMarkdown(d.ToMarkdown());
        Assert.Equal(d, back);
        Assert.Equal(d.ToMarkdown(), back.ToMarkdown());
        var empty = new SchemaDocumentation();
        Assert.Equal(empty, SchemaDocumentation.FromMarkdown(empty.ToMarkdown()));
    }

    [Fact]
    public void Missing_Sections_Parse_As_Empty()
    {
        var d = SchemaDocumentation.FromMarkdown("## Field Notes\n\nonly this\n");
        Assert.Equal("only this", d.FieldNotes);
        Assert.Equal("", d.BusinessDescription);
        Assert.Equal("", d.KnownIssues);
    }

    [Fact]
    public void Parse_Ignores_Preamble_Handles_CrLf_And_Keeps_Other_Headings_As_Text()
    {
        var d = SchemaDocumentation.FromMarkdown("# Title\r\n## Business Description\r\nline1\r\n## Other\r\nline2\r\n");
        Assert.Equal("line1\n## Other\nline2", d.BusinessDescription);
    }

    [Fact]
    public void Content_Is_Kept_As_Inert_Text()
    {
        var script = "<script>alert(1)</script> $(rm -rf /) {{ rule }}";
        var d = new SchemaDocumentation(businessDescription: script);
        Assert.Equal(script, SchemaDocumentation.FromMarkdown(d.ToMarkdown()).BusinessDescription);
    }

    [Fact]
    public void Section_Containing_A_Heading_Line_Is_Rejected()
    {
        Assert.Throws<ArgumentException>(() => new SchemaDocumentation(fieldNotes: "a\n## Known Issues\nb"));
    }

    [Fact]
    public void Null_Section_Or_Markdown_Is_Rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new SchemaDocumentation(businessDescription: null!));
        Assert.Throws<ArgumentNullException>(() => SchemaDocumentation.FromMarkdown(null!));
    }

    [Fact]
    public void Json_RoundTrip_Preserves_Document()
    {
        var json = JsonSerializer.Serialize(Full(), JsonSerializerOptions.Web);
        Assert.Contains("\"erpNotes\":\"erp\"", json);
        Assert.Equal(Full(), JsonSerializer.Deserialize<SchemaDocumentation>(json, JsonSerializerOptions.Web));
    }

    [Fact]
    public void Section_Update_Tracks_Metadata()
    {
        var now = DateTimeOffset.UtcNow;
        var updated = new SchemaDocumentation().WithSection(DocumentationSection.BusinessDescription, "updated", now, "tester");

        Assert.Equal("updated", updated.BusinessDescription);
        Assert.True(updated.SectionMetadata.TryGetValue("business-description", out var metadata));
        Assert.Equal(now, metadata!.LastModified);
        Assert.Equal("tester", metadata.LastModifiedBy);
    }

    [Fact]
    public void Section_Length_Limits_Are_Validated()
    {
        var tooLong = new string('x', 2001);
        var doc = new SchemaDocumentation(businessDescription: tooLong);
        var errors = doc.CheckValidationErrors();

        Assert.Contains(errors, e => e.Contains("Business Description", StringComparison.Ordinal));
    }

    [Fact]
    public void TryParseSection_Accepts_Keys_And_Headings()
    {
        Assert.True(SchemaDocumentation.TryParseSection("business-description", out var byKey));
        Assert.Equal(DocumentationSection.BusinessDescription, byKey);

        Assert.True(SchemaDocumentation.TryParseSection("Business Description", out var byHeading));
        Assert.Equal(DocumentationSection.BusinessDescription, byHeading);

        Assert.False(SchemaDocumentation.TryParseSection("unknown", out _));
    }
}
