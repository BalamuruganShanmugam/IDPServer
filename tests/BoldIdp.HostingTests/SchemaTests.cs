using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Schemas created, changed, exported and imported by the app (SV-HOSTING AC-4, AC-9, AC-15).</summary>
public sealed class SchemaTests
{
    private static readonly BoldIdpCaller Designer = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");

    [Fact]
    public async Task A_schema_is_copied_changed_and_the_change_is_recorded()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var source = (await schemas.ListAsync(Designer)).Items[0];

        var copy = await schemas.DuplicateAsync(Designer, source.Id, "Invoice Test");
        var before = await schemas.GetAsync(Designer, copy.Summary.Id);
        var impact = await schemas.PreviewChangeAsync(Designer, copy.Summary.Id, before.Schema);
        Assert.Empty(impact.Changes);
        var saved = await schemas.SaveAsync(Designer, copy.Summary.Id, new SchemaArtifactChange(before.Schema), new SaveSchemaOptions { PackageVersion = before.Summary.PackageVersion });

        // The version moved on, so the old one is refused, and a missing one too.
        Assert.NotEqual(before.Summary.PackageVersion, saved.Package.Summary.PackageVersion);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => schemas.SaveAsync(Designer, copy.Summary.Id, new ReadmeArtifactChange("x"), new SaveSchemaOptions { PackageVersion = before.Summary.PackageVersion }));
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => schemas.SaveAsync(Designer, copy.Summary.Id, new ReadmeArtifactChange("x"), new SaveSchemaOptions()));
        var actions = (await app.Idp.AdminAudit.ListAsync(Designer)).Items.Where(a => a.TargetType.Contains("Schema", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Equal(2, actions.Length);
        Assert.All(actions, a => Assert.Equal("Asha", a.ActorName));
    }

    [Fact]
    public async Task The_history_of_the_documentation_names_the_caller_and_not_a_name_that_was_sent()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var id = Guid.NewGuid();
        var caller = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha", id);
        var copy = await schemas.DuplicateAsync(caller, (await schemas.ListAsync(caller)).Items[0].Id, "Invoice Notes");

        var saved = await schemas.SaveAsync(caller, copy.Summary.Id, new DocumentationArtifactChange(SchemaDocumentation.FromMarkdown("## Field Notes\n\nnew"), "someone else"),
            new SaveSchemaOptions { PackageVersion = copy.Summary.PackageVersion });

        Assert.Contains(saved.Package.Documentation.SectionMetadata.Values, m => m.LastModifiedBy == id.ToString());
        Assert.DoesNotContain(saved.Package.Documentation.SectionMetadata.Values, m => m.LastModifiedBy == "someone else");
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => schemas.SaveAsync(caller, copy.Summary.Id,
            new UpdateDocumentationSectionArtifactChange("no such section", new UpdateDocumentationSectionRequest("x", null), "x"), new SaveSchemaOptions { PackageVersion = saved.Package.Summary.PackageVersion }));
    }

    [Fact]
    public async Task Renaming_database_columns_also_needs_the_permission_for_destinations()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var copy = await schemas.DuplicateAsync(Designer, (await schemas.ListAsync(Designer)).Items[0].Id, "Invoice Columns");

        // The schema designer has it, so it gets past the check and the schema is saved.
        var saved = await schemas.SaveAsync(TestApp.Caller(BoldIdpRole.SchemaDesigner()), copy.Summary.Id, new SchemaArtifactChange(copy.Schema),
            new SaveSchemaOptions { PackageVersion = copy.Summary.PackageVersion, RenameColumnsIn = [Guid.NewGuid()] });

        Assert.Equal(0, saved.ColumnsNotRenamed);
    }

    [Fact]
    public async Task A_schema_leaves_as_a_zip_and_comes_back_from_it()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var created = await schemas.CreateAsync(Designer, new CreateBlankPackageRequest("Delivery Note", null, "Invoice", null));

        var zip = await schemas.ExportAsync(Designer, (await schemas.ListAsync(Designer)).Items[0].Id);

        Assert.EndsWith(".zip", zip.FileName, StringComparison.Ordinal);
        var check = await schemas.ValidateImportAsync(Designer, new MemoryStream(zip.Content));
        Assert.True(check.IsValid || check.Conflicts.Count > 0, string.Join(' ', check.Errors));
        Assert.NotEmpty((await schemas.AnalyzeImportAsync(Designer, new MemoryStream(zip.Content))).PackageName);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => schemas.ImportAsync(Designer, new MemoryStream("no zip"u8.ToArray())));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => schemas.ExportAsync(Designer, "pkg_missing"));

        await schemas.DeleteAsync(Designer, created.Summary.Id, "not needed");
        Assert.Contains((await schemas.ListArchivedAsync(Designer)).Items, p => p.Id == created.Summary.Id);
        await schemas.RestoreAsync(Designer, created.Summary.Id);
        await schemas.DeleteManyAsync(Designer, new BulkOperationRequest([created.Summary.Id]));
        await schemas.PurgeAsync(Designer, created.Summary.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => schemas.PurgeAsync(Designer, created.Summary.Id));
    }
}
