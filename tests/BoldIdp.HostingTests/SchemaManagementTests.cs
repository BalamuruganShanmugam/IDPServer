using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>The methods for schemas that are used less often (SV-HOSTING AC-15).</summary>
public sealed class SchemaManagementTests
{
    private const string Invoice = "Invoice Processing";
    private static readonly BoldIdpCaller Admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");

    [Fact]
    public async Task A_schema_shows_its_rules_its_notes_its_use_and_its_test_results()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var id = await IdAsync(schemas, Invoice);
        var package = await schemas.GetAsync(Admin, id);
        Assert.Equal(0, (await schemas.GetUsageAsync(Admin, id)).UnderReview);
        await Steps.UploadAsync(app, Admin);

        Assert.Equal((Invoice, 1), ((await schemas.GetUsageAsync(Admin, id)).SchemaName, (await schemas.GetUsageAsync(Admin, id)).UnderReview));
        Assert.Empty(await schemas.ListReprocessingAsync(Admin, Invoice));
        Assert.Equal(package.Documentation.ToMarkdown(), await schemas.GetReadmeAsync(Admin, id));
        Assert.True((await schemas.ValidateAsync(Admin, id)).IsValid);

        var ran = await schemas.RunTestsAsync(Admin, id);
        Assert.Equal(package.Tests.Count, ran.Results.Count);
        Assert.Equal(ran.Results.Select(r => r.TestCaseId), (await schemas.GetTestResultsAsync(Admin, id)).Results.Select(r => r.TestCaseId));

        // The rules of the schema on typed values: an invoice without anything breaks them.
        var broken = await schemas.RunRulesAsync(Admin, id, new Dictionary<string, string?>());
        var fine = await schemas.RunRulesAsync(Admin, id, new Dictionary<string, string?>
        {
            ["InvoiceNumber"] = "INV-1",
            ["InvoiceDate"] = "2026-03-14",
            ["VendorName"] = "Contoso",
            ["TotalAmount"] = "420.00",
            ["Currency"] = "USD"
        });
        Assert.False(broken.IsValid);
        Assert.True(fine.IsValid, System.Text.Json.JsonSerializer.Serialize(fine));

        foreach (var call in new Func<string, Task>[]
        {
            p => schemas.GetUsageAsync(Admin, p), p => schemas.GetClientValidationAsync(Admin, p), p => schemas.GetReadmeAsync(Admin, p), p => schemas.ValidateAsync(Admin, p),
            p => schemas.RunTestsAsync(Admin, p), p => schemas.GetTestResultsAsync(Admin, p), p => schemas.RunRulesAsync(Admin, p)
        })
        {
            await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => call("pkg_missing"));
        }
    }

    [Fact]
    public async Task The_notes_can_be_seen_as_a_page_before_they_are_saved()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var id = await IdAsync(schemas, Invoice);

        var html = await schemas.PreviewDocumentationAsync(Admin, id, new Dictionary<string, string> { ["field-notes"] = "Check the date <script>x</script>" });

        Assert.Contains("Check the date &lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Check the date", await schemas.GetReadmeAsync(Admin, id), StringComparison.Ordinal);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => schemas.PreviewDocumentationAsync(Admin, id, new Dictionary<string, string> { ["NoSuchSection"] = "x" }));
    }

    [Fact]
    public async Task The_words_that_recognise_a_document_are_changed()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var copy = await schemas.DuplicateAsync(Admin, await IdAsync(schemas, Invoice), "Invoice Words");
        var words = new ClassifierDto([new KeywordDto("Rechnung", 0.9)], null, null, 0.6, null, null);

        var saved = await schemas.SaveClassifierAsync(Admin, copy.Summary.Id, words, new SaveSchemaOptions { PackageVersion = copy.Summary.PackageVersion });

        var classifier = (await schemas.GetAsync(Admin, saved.Package.Summary.Id)).Classifier;
        Assert.Equal("Rechnung", Assert.Single(classifier.Keywords).Term);
        Assert.Equal(0.6, classifier.Threshold);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => schemas.SaveClassifierAsync(Admin, copy.Summary.Id, words, new SaveSchemaOptions { PackageVersion = copy.Summary.PackageVersion }));
        var wrong = await Assert.ThrowsAsync<BoldIdpValidationException>(() => schemas.SaveClassifierAsync(Admin, copy.Summary.Id, words with { RegexPatterns = ["("] }, new SaveSchemaOptions()));
        Assert.Contains("Invalid regex pattern", wrong.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_chosen_parts_of_a_schema_are_copied()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var id = await IdAsync(schemas, Invoice);
        var template = await schemas.GetDuplicateTemplateAsync(Admin, id);
        Assert.Equal((id, Invoice), (template.SourcePackageId, template.SourcePackageName));
        var full = await schemas.DuplicateAsync(Admin, id, "Invoice Checked");
        var rules = new ClientValidationDto([new ClientValidationRuleDto("InvoiceNumber", true, "Length", "3,20", 80)], null);
        await schemas.SaveAsync(Admin, full.Summary.Id, new ClientValidationArtifactChange(rules), new SaveSchemaOptions { PackageVersion = full.Summary.PackageVersion });
        var shown = Assert.Single((await schemas.GetClientValidationAsync(Admin, full.Summary.Id)).Rules!);
        Assert.Equal(("InvoiceNumber", true, "Length", "3,20", 80), (shown.FieldName, shown.Required, shown.ValidationType, shown.Rule, shown.MinimumConfidence));

        var copy = await schemas.DuplicatePartsAsync(Admin, full.Summary.Id, new DuplicatePackageAdvancedRequest("Invoice Light", "Only the fields", "Finance", null, CopyValidation: false));

        Assert.Equal(("Invoice Light", "Only the fields"), (copy.Summary.SchemaName, copy.Summary.Description));
        Assert.Empty(copy.ValidationRules);
        Assert.Equal((await schemas.GetAsync(Admin, id)).Schema.Fields.Count, copy.Schema.Fields.Count);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => schemas.GetDuplicateTemplateAsync(Admin, "pkg_missing"));
    }

    [Fact]
    public async Task A_schema_is_switched_off_and_on_and_a_built_in_one_gets_its_first_state_back()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var id = await IdAsync(schemas, Invoice);
        var original = await schemas.GetAsync(Admin, id);

        Assert.Equal("Disabled", (await schemas.DisableAsync(Admin, id)).Summary.Status);
        Assert.Equal("Enabled", (await schemas.EnableAsync(Admin, id)).Summary.Status);

        var changed = await schemas.SaveClassifierAsync(Admin, id, new ClassifierDto([new KeywordDto("Rechnung", 0.9)], null, null, 0.6, null, null),
            new SaveSchemaOptions { PackageVersion = (await schemas.GetAsync(Admin, id)).Summary.PackageVersion });
        Assert.NotEqual(original.Classifier.Keywords.Count, changed.Package.Classifier.Keywords.Count);
        Assert.Equal(original.Classifier.Keywords.Select(k => k.Term), (await schemas.ResetAsync(Admin, id)).Classifier.Keywords.Select(k => k.Term));
        // An own schema has no first state.
        var own = await schemas.DuplicateAsync(Admin, id, "Own");
        await Assert.ThrowsAsync<BoldIdpForbiddenException>(() => schemas.ResetAsync(Admin, own.Summary.Id));
    }

    [Fact]
    public async Task A_schema_is_moved_to_another_place_in_a_zip()
    {
        await using var here = await TestApp.StartAsync();
        var schemas = here.Idp.Schemas;
        var created = await schemas.DuplicateAsync(Admin, await IdAsync(schemas, Invoice), "Delivery Note");
        var id = created.Summary.Id;
        var parts = new ConfigureExportRequest(IncludeTests: false);

        var estimate = await schemas.EstimateExportAsync(Admin, id, parts);
        Assert.True(estimate.EstimatedSize > 0);
        Assert.Empty(estimate.ValidationErrors);
        Assert.Single(estimate.ExcludedArtifacts);
        Assert.True((await schemas.ValidateExportAsync(Admin, id, parts)).IsValid);
        var zip = (await schemas.ExportAsync(Admin, id)).Content;

        // Here it exists already.
        Assert.True((await schemas.FindImportConflictsAsync(Admin, new MemoryStream(zip), new ResolveConflictRequest(ConflictType.PackageNameExists, ConflictResolution.RenameNew))).HasConflicts);
        Assert.Equal("Delivery Note Copy", (await schemas.ImportAsync(Admin, new MemoryStream(zip))).Package.Summary.SchemaName);

        await using var there = await TestApp.StartAsync();
        var chosen = await there.Idp.Schemas.ConfigureImportAsync(Admin, new MemoryStream(zip), new ConfigureImportRequest(ImportTests: false));
        Assert.Empty(chosen.ValidationErrors);
        Assert.True(chosen.SelectedArtifacts.Count < chosen.AvailableArtifacts.Count);
        Assert.False((await there.Idp.Schemas.FindImportConflictsAsync(Admin, new MemoryStream(zip), new ResolveConflictRequest(ConflictType.PackageNameExists, ConflictResolution.RenameNew))).HasConflicts);
        var imported = (await there.Idp.Schemas.ImportAsync(Admin, new MemoryStream(zip))).Package;
        Assert.Equal("Delivery Note", imported.Summary.SchemaName);
        Assert.Equal(created.Schema.Fields.Select(f => f.Name), (await there.Idp.Schemas.GetAsync(Admin, imported.Summary.Id)).Schema.Fields.Select(f => f.Name));
    }

    [Fact]
    public async Task An_administrator_manages_many_schemas_at_once()
    {
        await using var app = await TestApp.StartAsync();
        var schemas = app.Idp.Schemas;
        var source = await IdAsync(schemas, Invoice);
        var before = await schemas.GetStatisticsAsync(Admin);
        string[] ids = [(await schemas.DuplicateAsync(Admin, source, "First")).Summary.Id, (await schemas.DuplicateAsync(Admin, source, "Second")).Summary.Id];
        var both = new BulkOperationRequest([.. ids, "pkg_missing"]);

        async Task AllAsync(Func<BoldIdpCaller, BulkOperationRequest, CancellationToken, Task<BulkOperationResponse>> change, string status)
        {
            var done = await change(Admin, both, default);
            Assert.Equal((2, 1), (done.SuccessCount, done.FailureCount));
            Assert.All((await schemas.ListAsync(Admin, includeArchived: true)).Items.Where(p => ids.Contains(p.Id)), p => Assert.Equal(status, p.Status));
        }

        await AllAsync(schemas.DisableManyAsync, "Disabled");
        await AllAsync(schemas.EnableManyAsync, "Enabled");
        await AllAsync(schemas.DeleteManyAsync, "Archived");
        Assert.Equal(before.ArchivedPackages + 2, (await schemas.GetStatisticsAsync(Admin)).ArchivedPackages);
        var restored = await schemas.RestoreManyAsync(Admin, both);
        Assert.Equal((2, 1), (restored.SuccessCount, restored.FailureCount));
        Assert.Empty((await schemas.ListArchivedAsync(Admin)).Items);

        Assert.Equal(before.TotalPackages + 2, (await schemas.ListForAdministrationAsync(Admin)).TotalCount);
        var detail = await schemas.GetForAdministrationAsync(Admin, ids[0]);
        Assert.Equal((await schemas.GetAsync(Admin, ids[0])).Schema.Fields.Count, detail.SchemaFields);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => schemas.GetForAdministrationAsync(Admin, "pkg_missing"));

        await schemas.ChangeOwnerAsync(Admin, ids[0], "mei");
        Assert.Equal(ids[0], Assert.Single((await schemas.ListOfUserAsync(Admin, "mei")).Items).Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => schemas.ChangeOwnerAsync(Admin, "pkg_missing", "mei"));

        Assert.NotEmpty((await schemas.GetSystemHealthAsync(Admin)).Components);
        Assert.Single((await schemas.RunMaintenanceAsync(Admin, [MaintenanceOperation.ValidateIntegrity])).CompletedOperations);
    }

    private static async Task<string> IdAsync(IBoldIdpSchemas schemas, string name) => (await schemas.ListAsync(Admin)).Items.Single(p => p.SchemaName == name).Id;
}
