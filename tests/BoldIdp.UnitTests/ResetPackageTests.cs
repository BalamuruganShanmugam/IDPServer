using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Reset puts a built-in schema back to its shipped fields; custom schemas have nothing to reset to.</summary>
public sealed class ResetPackageTests
{
    private const string InvoiceId = "system.invoice-processing";

    private static (ResetPackageCommandHandler Reset, SaveArtifactCommandHandler Save, InMemorySchemaPackageRepository Repo) Setup()
    {
        var source = new SystemSchemaPackageLibrary();
        var repo = new InMemorySchemaPackageRepository(source);
        return (new ResetPackageCommandHandler(repo, source, TimeProvider.System), new SaveArtifactCommandHandler(repo, TimeProvider.System), repo);
    }

    [Fact]
    public async Task Built_In_Schema_Gets_Its_Shipped_Fields_Back()
    {
        var (reset, save, repo) = Setup();
        var shipped = new SystemSchemaPackageLibrary().GetAll().First(p => p.PackageId.Value == InvoiceId);
        var version = (await repo.GetAsync(new PackageId(InvoiceId)))!.Package.PackageVersion.Value;
        var edited = new SchemaDefinition(shipped.SchemaName, shipped.DocumentType, [.. shipped.Schema.Fields, new FieldDefinition("Extra", FieldDataType.String, false, null, 99)], shipped.Schema.Rules);
        Assert.Equal(SchemaPackageOutcome.Success, (await save.Handle(new SaveArtifactCommand(InvoiceId, version, new SchemaArtifactChange(edited), true, true), default)).Outcome);

        var result = await reset.Handle(new ResetPackageCommand(InvoiceId, true, true), default);

        Assert.Equal(SchemaPackageOutcome.Success, result.Outcome);
        var stored = (await repo.GetAsync(new PackageId(InvoiceId)))!.Package;
        Assert.Equal(shipped.Schema.Fields, stored.Schema.Fields);
    }

    [Fact]
    public async Task Reset_Of_An_Unchanged_Built_In_Schema_Changes_Nothing()
    {
        var (reset, _, repo) = Setup();
        var before = (await repo.GetAsync(new PackageId(InvoiceId)))!.Package.PackageVersion.Value;
        await reset.Handle(new ResetPackageCommand(InvoiceId, true, true), default);
        Assert.Equal(before, (await repo.GetAsync(new PackageId(InvoiceId)))!.Package.PackageVersion.Value);
    }

    [Fact]
    public async Task Custom_Schema_Cannot_Be_Reset()
    {
        var (reset, _, repo) = Setup();
        var created = await new CreateBlankPackageCommandHandler(repo, TimeProvider.System, new GuidPackageIdGenerator())
            .Handle(new CreateBlankPackageCommand(new CreateBlankPackageRequest("Mine", null, "Mine", "Finance", null), true), default);
        var result = await reset.Handle(new ResetPackageCommand(created.Package!.Summary.Id, true, true), default);
        Assert.Equal(SchemaPackageOutcome.Immutable, result.Outcome);
    }

    [Fact]
    public async Task Only_Built_In_Schemas_Offer_Reset()
    {
        var (_, _, repo) = Setup();
        var system = await repo.GetAsync(new PackageId(InvoiceId));
        Assert.Contains(SchemaPackageActions.Reset, SchemaPackageMapper.AllowedActions(system!, true));
    }
}
