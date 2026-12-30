using System.Text.Json;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>The "require manual review" setting was removed. Copies keep the other settings, and older schema files that name it still work.</summary>
public sealed class ReviewSettingsCompatibilityTests
{
    private const string InvoiceId = "system.invoice-processing";
    private static readonly ReviewSettingsDefinition Settings = new(true, true);
    private readonly SystemSchemaPackageLibrary _library = new();
    private readonly InMemorySchemaPackageRepository _repo;
    private readonly GuidPackageIdGenerator _ids = new();

    public ReviewSettingsCompatibilityTests() => _repo = new InMemorySchemaPackageRepository(_library);

    private async Task<SchemaPackage> StoredWithSettingsAsync()
    {
        var record = (await _repo.GetAsync(new PackageId(InvoiceId)))!;
        var package = record.Package.WithReviewSettings(Settings);
        Assert.True(await _repo.ReplaceAsync(record, record with { Package = package }));
        return package;
    }

    private async Task<ReviewSettingsDefinition> SettingsOfAsync(string id) => (await _repo.GetAsync(new PackageId(id)))!.Package.ReviewSettings;

    [Fact]
    public void Stored_settings_that_still_name_it_are_read_without_it() =>
        Assert.Equal(new ReviewSettingsDefinition(false, true), JsonSerializer.Deserialize<ReviewSettingsDefinition>(
            """{"requireManualReview":true,"highlightFailedFields":false,"blockExportOnValidationFailure":true}""", new JsonSerializerOptions(JsonSerializerDefaults.Web)));

    [Fact]
    public async Task A_duplicate_keeps_the_settings_of_the_original()
    {
        await StoredWithSettingsAsync();

        var result = await new DuplicatePackageCommandHandler(_repo, TimeProvider.System, _ids)
            .Handle(new DuplicatePackageCommand(InvoiceId, null, true), default);

        Assert.Equal(Settings, await SettingsOfAsync(result.Package!.Summary.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_advanced_duplicate_copies_the_settings_only_when_asked(bool copyValidation)
    {
        await StoredWithSettingsAsync();

        var result = await new DuplicatePackageAdvancedCommandHandler(_repo, TimeProvider.System, _ids)
            .Handle(new DuplicatePackageAdvancedCommand(InvoiceId, new DuplicatePackageAdvancedRequest("Advanced", null, "Invoice", null, CopyValidation: copyValidation), true), default);

        Assert.Equal(copyValidation ? Settings : ReviewSettingsDefinition.Default, await SettingsOfAsync(result.Package!.Summary.Id));
    }

    [Fact]
    public async Task An_import_keeps_the_settings_of_the_file()
    {
        var files = SchemaPackageFileSet.ToFiles(await StoredWithSettingsAsync()).ToList();
        var validator = new SchemaPackageValidator(Options.Create(new SchemaPackageValidationOptions()), _library);

        var result = await new ImportPackageCommandHandler(validator, _repo, _ids, TimeProvider.System).Handle(new ImportPackageCommand(files, true), default);

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(Settings, await SettingsOfAsync(result.Response!.Package.Summary.Id));
    }
}
