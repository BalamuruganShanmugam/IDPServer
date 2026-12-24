using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>0001: a new, imported, duplicated or reset schema starts with "require manual review" on. Schemas already stored keep their setting.</summary>
public sealed class ManualReviewDefaultTests
{
    private const string InvoiceId = "system.invoice-processing";
    private static readonly ReviewSettingsDefinition Off = new(false, true, true);
    private readonly SystemSchemaPackageLibrary _library = new();
    private readonly InMemorySchemaPackageRepository _repo;
    private readonly GuidPackageIdGenerator _ids = new();

    public ManualReviewDefaultTests() => _repo = new InMemorySchemaPackageRepository(_library);

    // An invoice schema as it is stored on a server where somebody (or an earlier version) has the setting off.
    private async Task<SchemaPackage> StoredWithSettingOffAsync()
    {
        var record = (await _repo.GetAsync(new PackageId(InvoiceId)))!;
        var off = record.Package.WithReviewSettings(Off);
        Assert.True(await _repo.ReplaceAsync(record, record with { Package = off }));
        return off;
    }

    private async Task<SchemaPackage> StoredAsync(string id) => (await _repo.GetAsync(new PackageId(id)))!.Package;

    [Fact]
    public async Task A_new_schema_starts_with_manual_review_on()
    {
        var result = await new CreateBlankPackageCommandHandler(_repo, TimeProvider.System, _ids)
            .Handle(new CreateBlankPackageCommand(new CreateBlankPackageRequest("Mine", null, "Mine", null), true), default);

        Assert.True((await StoredAsync(result.Package!.Summary.Id)).ReviewSettings.RequireManualReview);
    }

    [Fact]
    public void The_built_in_schemas_of_a_new_installation_start_with_manual_review_on() =>
        Assert.All(_library.GetAll(), p => Assert.True(p.ReviewSettings.RequireManualReview, p.SchemaName));

    [Fact]
    public async Task A_duplicate_starts_with_manual_review_on_and_keeps_the_other_settings()
    {
        await StoredWithSettingOffAsync();

        var result = await new DuplicatePackageCommandHandler(_repo, TimeProvider.System, _ids)
            .Handle(new DuplicatePackageCommand(InvoiceId, null, true), default);

        Assert.Equal(Off with { RequireManualReview = true }, (await StoredAsync(result.Package!.Summary.Id)).ReviewSettings);
        Assert.Equal(Off, (await StoredAsync(InvoiceId)).ReviewSettings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_advanced_duplicate_starts_with_manual_review_on(bool copyValidation)
    {
        await StoredWithSettingOffAsync();

        var result = await new DuplicatePackageAdvancedCommandHandler(_repo, TimeProvider.System, _ids)
            .Handle(new DuplicatePackageAdvancedCommand(InvoiceId, new DuplicatePackageAdvancedRequest("Advanced", null, "Invoice", null, CopyValidation: copyValidation), true), default);

        var settings = (await StoredAsync(result.Package!.Summary.Id)).ReviewSettings;
        Assert.True(settings.RequireManualReview);
        Assert.Equal(copyValidation, settings.BlockExportOnValidationFailure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_import_starts_with_manual_review_on_whatever_the_file_says(bool fileHasValidation)
    {
        var files = SchemaPackageFileSet.ToFiles(await StoredWithSettingOffAsync()).Where(f => fileHasValidation || f.Path != "validation.json").ToList();
        var validator = new SchemaPackageValidator(Options.Create(new SchemaPackageValidationOptions()), _library);

        var result = await new ImportPackageCommandHandler(validator, _repo, _ids, TimeProvider.System)
            .Handle(new ImportPackageCommand(files, true), default);

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        var settings = (await StoredAsync(result.Response!.Package.Summary.Id)).ReviewSettings;
        Assert.True(settings.RequireManualReview);
        Assert.Equal(fileHasValidation, settings.BlockExportOnValidationFailure);
    }

    [Fact]
    public async Task A_reset_turns_manual_review_on()
    {
        await StoredWithSettingOffAsync();

        await new ResetPackageCommandHandler(_repo, _library, TimeProvider.System).Handle(new ResetPackageCommand(InvoiceId, true, true), default);

        Assert.True((await StoredAsync(InvoiceId)).ReviewSettings.RequireManualReview);
    }

    [Fact]
    public async Task Saving_a_stored_schema_keeps_its_setting()
    {
        var stored = await StoredWithSettingOffAsync();

        var result = await new SaveArtifactCommandHandler(_repo, TimeProvider.System)
            .Handle(new SaveArtifactCommand(InvoiceId, stored.PackageVersion.Value, new SchemaArtifactChange(stored.Schema), true, true), default);

        Assert.Equal(SchemaPackageOutcome.Success, result.Outcome);
        Assert.Equal(Off, (await StoredAsync(InvoiceId)).ReviewSettings);
    }
}
