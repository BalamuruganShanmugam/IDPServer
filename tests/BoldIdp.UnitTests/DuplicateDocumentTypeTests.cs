using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>A duplicate or import of the Document Classifier (type Unknown) becomes a normal "Other" schema; other types are kept.</summary>
public sealed class DuplicateDocumentTypeTests
{
    [Theory]
    [InlineData("Unknown", "Other")]
    [InlineData("unknown", "Other")]
    [InlineData("Invoice", "Invoice")]
    [InlineData("Insurance Claim", "Insurance Claim")]
    public void Unknown_Becomes_Other_And_Other_Types_Are_Kept(string source, string expected) =>
        Assert.Equal(expected, PackageRules.CustomDocumentType(source));

    [Fact]
    public void Copied_Tests_Follow_The_New_Name_And_Type()
    {
        var test = new TestDefinition("claim.pdf", "Unknown", "Document Classifier", [], null);
        var copy = PackageRules.DuplicateTest(test, "Claims", "Unknown", "Other");
        Assert.Equal("Other", copy.ExpectedClassification);
        Assert.Equal("Claims", copy.ExpectedSchema);
    }

    [Fact]
    public void An_Exported_Document_Classifier_Imports_As_Other()
    {
        var classifier = new SystemSchemaPackageLibrary().FindByDocumentType("Unknown")!;
        var imported = SchemaPackageFileSet.FromValidatedFiles(SchemaPackageFileSet.ToFiles(classifier), new PackageId("imported"), DateTimeOffset.UnixEpoch);
        Assert.Equal("Other", imported.DocumentType);
        Assert.Equal("Other", imported.Schema.DocumentType);
        Assert.All(imported.Tests, t => Assert.NotEqual("Unknown", t.ExpectedClassification, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_Exported_Document_Classifier_Imports_With_A_Starting_Keyword()
    {
        // The built-in classifier matches on nothing; a custom copy must have a signal to pass the package rules.
        var classifier = new SystemSchemaPackageLibrary().FindByDocumentType("Unknown")!;
        Assert.Contains(ClassifierDefinitionChecks.NoSignalMessage, ClassifierDefinitionChecks.Check(classifier.Classifier));
        var imported = SchemaPackageFileSet.FromValidatedFiles(SchemaPackageFileSet.ToFiles(classifier), new PackageId("imported"), DateTimeOffset.UnixEpoch);
        Assert.Equal(classifier.SchemaName, Assert.Single(imported.Classifier.Keywords).Term);
        Assert.DoesNotContain(ClassifierDefinitionChecks.NoSignalMessage, ClassifierDefinitionChecks.Check(imported.Classifier));
    }

    [Fact]
    public void A_Classifier_With_Signals_Or_From_Another_Type_Is_Kept()
    {
        var invoice = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;
        Assert.Same(invoice.Classifier, PackageRules.CustomClassifier(invoice.Classifier, "Invoice", "Invoice Copy"));
        var empty = new SystemSchemaPackageLibrary().FindByDocumentType("Unknown")!.Classifier;
        Assert.Same(empty, PackageRules.CustomClassifier(empty, "Invoice", "Copy"));
        Assert.Equal("Claims", Assert.Single(PackageRules.CustomClassifier(empty, "Unknown", "Claims").Keywords).Term);
    }
}
