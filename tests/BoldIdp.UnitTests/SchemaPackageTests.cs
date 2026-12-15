using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SchemaPackageTests
{
    private static PackageMetadata Meta() => new(new PackageId("invoice"), new PackageVersion("1.0.0"),
        new SchemaVersion("1.0"), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), SchemaSource.System, true);

    private static MappingDefinition Map() => new(MappingDestination.Custom, Array.Empty<MappingEntryDefinition>());

    private static SchemaPackage Pkg(IEnumerable<MappingDefinition>? m = null, IEnumerable<TestDefinition>? t = null) =>
        new(Meta(), "Invoice", "Invoice Processing", new SchemaDefinition("Invoice Processing", "Invoice", Array.Empty<FieldDefinition>()), new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), m, t);

    [Fact]
    public void Creation_AssignsFieldsAndMetadata()
    {
        var p = Pkg();
        Assert.Equal("invoice", p.PackageId.Value);
        Assert.Equal("Invoice", p.DocumentType);
        Assert.Equal("Invoice Processing", p.SchemaName);
        Assert.Equal("1.0.0", p.PackageVersion.Value);
        Assert.Equal("1.0", p.SchemaVersion.Value);
        Assert.Equal(SchemaSource.System, p.SchemaSource);
        Assert.Equal(DateTimeOffset.UnixEpoch, p.CreatedDate);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(1), p.UpdatedDate);
        Assert.True(p.Enabled);
        Assert.Empty(p.Mappings);
        Assert.Empty(p.Tests);
    }

    [Fact]
    public void Aggregate_OwnsAssets()
    {
        var m = Map(); var t = new TestDefinition("sample.pdf", "Invoice", "Invoice Processing", null, null);
        var p = Pkg([m], [t]);
        Assert.Same(m, Assert.Single(p.Mappings));
        Assert.Same(t, Assert.Single(p.Tests));
        Assert.NotNull(p.Schema); Assert.NotNull(p.Classifier); Assert.NotNull(p.Documentation);
    }

    [Fact]
    public void Collections_AreCopiedAndReadOnly()
    {
        var list = new List<MappingDefinition> { Map() };
        var p = Pkg(list);
        list.Clear();
        Assert.Single(p.Mappings);
    }

    [Fact]
    public void NullAndBlankInputs_Rejected()
    {
        var s = new SchemaDefinition("Invoice Processing", "Invoice", Array.Empty<FieldDefinition>()); var c = new ClassifierDefinition(null, null, null, 0.7, null, null); var d = new SchemaDocumentation();
        Assert.Throws<ArgumentNullException>(() => new SchemaPackage(null!, "a", "b", s, c, d));
        Assert.Throws<ArgumentException>(() => new SchemaPackage(Meta(), " ", "b", s, c, d));
        Assert.Throws<ArgumentException>(() => new SchemaPackage(Meta(), "a", "", s, c, d));
        Assert.Throws<ArgumentNullException>(() => new SchemaPackage(Meta(), "a", "b", null!, c, d));
        Assert.Throws<ArgumentNullException>(() => new SchemaPackage(Meta(), "a", "b", s, null!, d));
        Assert.Throws<ArgumentNullException>(() => new SchemaPackage(Meta(), "a", "b", s, c, null!));
        Assert.Throws<ArgumentException>(() => Pkg([null!]));
        Assert.Throws<ArgumentException>(() => new PackageId(""));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.0.0")]
    [InlineData("a.b")]
    [InlineData("")]
    [InlineData("01.0")]
    public void InvalidSchemaVersion_Rejected(string v) => Assert.Throws<ArgumentException>(() => new SchemaVersion(v));

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.0.0.0")]
    [InlineData("x")]
    [InlineData("1.0.01")]
    public void InvalidPackageVersion_Rejected(string v) => Assert.Throws<ArgumentException>(() => new PackageVersion(v));

    [Fact]
    public void Projection_IsLossless()
    {
        var md = Pkg().ToSchemaMetadata();
        Assert.Equal(new SchemaMetadata("Invoice Processing", new SchemaVersion("1.0"), SchemaSource.System), md);
    }
}
