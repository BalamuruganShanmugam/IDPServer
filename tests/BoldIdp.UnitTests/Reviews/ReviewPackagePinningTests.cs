using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>REQ-2 (FR-7D.9): a review keeps the package version it started with, as ABBYY keeps skill versions in use.</summary>
public sealed class ReviewPackagePinningTests
{
    private sealed class Packages(SchemaPackage current) : ISchemaPackageRepository
    {
        public SchemaPackage Current { get; set; } = current;
        public Task<IReadOnlyList<SchemaPackageRecord>> ListAsync(bool includeArchived = false, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SchemaPackageRecord>>([new SchemaPackageRecord(Current)]);
        public Task<SchemaPackageRecord?> GetAsync(PackageId packageId, CancellationToken cancellationToken = default) => Task.FromResult<SchemaPackageRecord?>(new(Current));
        public Task AddAsync(SchemaPackage package, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> ReplaceAsync(SchemaPackageRecord expected, SchemaPackageRecord replacement, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> PurgeAsync(PackageId packageId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static readonly SchemaPackage Library = new SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

    private static SchemaPackage Version(string version, SchemaDefinition? schema = null) =>
        new(Library.Metadata with { PackageVersion = new PackageVersion(version), Enabled = true }, Library.DocumentType, Library.SchemaName, schema ?? Library.Schema,
            Library.Classifier, Library.Documentation, Library.Mappings, Library.Tests, Library.ValidationRules, Library.TestAssetFiles, Library.ReviewSettings);

    private static Review NewInvoiceReview() => Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice.pdf", "Invoice", Library.SchemaName, "1",
        [ReviewReason.LowConfidence], [Field("Invoice Number", "INV-1", 0.99m, FieldValidationStatus.Validated)], Now);

    [Fact]
    public async Task A_Pinned_Review_Keeps_Its_Version_After_The_Package_Changes()
    {
        var versions = new InMemoryPackageVersionStore();
        var packages = new Packages(Version("1.0.1"));
        var review = NewInvoiceReview();
        await ReviewPackages.PinAsync(versions, review, packages.Current, default);

        // Rename InvoiceNumber in the new version: the open review still sees the old schema.
        var renamed = new SchemaDefinition(Library.Schema.SchemaName, Library.Schema.DocumentType,
            Library.Schema.Fields.Select(f => f.Name == "InvoiceNumber" ? new FieldDefinition("InvoiceNo", f.DataType, f.Required, f.Hints, f.Pattern, f.AllowedValues, f.DisplayOrder) : f).ToList());
        packages.Current = Version("1.0.2", renamed);

        var resolved = await ReviewPackages.ResolveAsync(versions, packages, review, default);
        Assert.Equal("1.0.1", resolved!.PackageVersion.Value);
        Assert.Contains(resolved.Schema.Fields, f => f.Name == "InvoiceNumber");

        var newReview = NewInvoiceReview();
        await ReviewPackages.PinAsync(versions, newReview, packages.Current, default);
        Assert.Contains((await ReviewPackages.ResolveAsync(versions, packages, newReview, default))!.Schema.Fields, f => f.Name == "InvoiceNo");
    }

    [Fact]
    public async Task A_Review_Created_Before_Pinning_Is_Pinned_To_The_Current_Version_On_First_Use()
    {
        var versions = new InMemoryPackageVersionStore();
        var packages = new Packages(Version("2.0.0"));
        var review = NewInvoiceReview();
        Assert.Null(await versions.GetPinAsync(review.Id));

        Assert.Equal("2.0.0", (await ReviewPackages.ResolveAsync(versions, packages, review, default))!.PackageVersion.Value);
        packages.Current = Version("2.0.1");
        Assert.Equal("2.0.0", (await ReviewPackages.ResolveAsync(versions, packages, review, default))!.PackageVersion.Value);
        Assert.Equal(1, await versions.CountPinsAsync(Library.PackageId.Value, "2.0.0"));
    }

    [Fact]
    public async Task A_Pinned_Version_Survives_Retention_And_Only_The_Latest_Three_Others_Stay()
    {
        var versions = new InMemoryPackageVersionStore();
        var review = NewInvoiceReview();
        await ReviewPackages.PinAsync(versions, review, Version("1.0.1"), default);
        foreach (var v in new[] { "1.0.2", "1.0.3", "1.0.4", "1.0.5", "1.0.6" }) await versions.SaveAsync(Version(v));

        var id = Library.PackageId.Value;
        Assert.NotNull(await versions.GetAsync(id, "1.0.1"));   // pinned
        Assert.Null(await versions.GetAsync(id, "1.0.2"));
        Assert.Null(await versions.GetAsync(id, "1.0.3"));
        Assert.NotNull(await versions.GetAsync(id, "1.0.6"));
    }

    [Fact]
    public async Task Without_A_Version_Store_The_Current_Package_Is_Used() =>
        Assert.Equal("3.0.0", (await ReviewPackages.ResolveAsync(null, new Packages(Version("3.0.0")), NewInvoiceReview(), default))!.PackageVersion.Value);
}
