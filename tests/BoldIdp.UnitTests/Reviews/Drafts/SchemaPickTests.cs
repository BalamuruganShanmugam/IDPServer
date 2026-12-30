using BoldIdp.Application.Reviews;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using BoldIdp.UnitTests.Reviews.Audit;
using FieldDefinition = BoldIdp.Domain.SchemaPackages.FieldDefinition;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Drafts;

/// <summary>Work item 0001 (ST-SCHSEL 9-11): two close schemas of the same kind are picked by a person before the review can be approved.</summary>
public sealed class SchemaPickTests
{
    private sealed class Schemas : IExtractionSchemaService
    {
        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) => Task.FromResult<ExtractionSchema?>(null);
    }

    private sealed class NoSystemPackages : BoldIdp.Application.SchemaPackages.ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class Env
    {
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly InMemoryReviewAuditRepository Audit = new();
        public readonly BoldIdp.Infrastructure.InMemoryDocumentRepository Documents = new();
        public readonly InMemorySchemaPackageRepository Packages = new(new NoSystemPackages());
        public ReviewEventDrain Drain = null!;
        public ReviewLockService Locks = null!;
        public Review Review = null!;

        public static async Task<Env> CreateAsync(SchemaReviewReason? reason = SchemaReviewReason.PersonPicks)
        {
            var e = new Env();
            e.Drain = new ReviewEventDrain(e.Audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service, documents: e.Documents);
            e.Locks = new ReviewLockService(new ReviewTenantGuard(e.Reviews, new PlaceholderReviewerRoleLookup()), e.Reviews, new ReviewLockOptions(), e.Drain);
            await e.Packages.AddAsync(Pkg("Plan A", true));
            await e.Packages.AddAsync(Pkg("Plan B", true));
            await e.Packages.AddAsync(Pkg("Plan Off", false));
            await e.Packages.AddAsync(Pkg("Plan Far", true));
            e.Review = NewReview(Field("Name", "x", 0.95m, FieldValidationStatus.Validated));
            await e.Reviews.SaveAsync(e.Review);
            await e.Documents.UpsertAsync(new DocumentContext
            {
                Id = e.Review.DocumentId,
                TenantId = Tenant,
                Status = DocumentStatus.ReviewRequired,
                DocumentType = "Plan",
                SchemaName = "Plan A",
                SchemaVersion = "1.0",
                MatchedSchema = "Plan A",
                ClassificationResult = new ClassificationResult(e.Review.DocumentId, "Plan", 0.9m, "m", "1", "Classified", ["Plan"])
                {
                    MatchedSchema = "Plan A",
                    SchemaReview = reason,
                    SchemaCandidates = [new("Plan A", "Plan", false, 0.90m), new("Plan B", "Plan", false, 0.85m), new("Plan Off", "Plan", false, 0.84m), new("Plan Far", "Plan", false, 0.40m)]
                }
            });
            await e.Locks.AcquireAsync(Tenant, e.Review.Id, UserA, false, default);
            return e;
        }

        public Task<ApproveReviewResponse> ApproveAsync() =>
            new ApproveReviewCommandHandler(Locks, Reviews, Audit, Drain, new Schemas(), Documents)
                .Handle(new ApproveReviewCommand(Tenant, UserA, Review.Id, false, null, null, ReviewRowVersion.Encode(Review.RowVersion)), default);

        public async Task<DocumentContext> DocumentAsync() => (await Documents.GetByIdAsync(Review.DocumentId))!;
    }

    private static SchemaPackage Pkg(string schema, bool enabled) =>
        new(new PackageMetadata(new PackageId("p." + schema.Replace(' ', '-').ToLowerInvariant()), new PackageVersion("1.2.0"), new SchemaVersion("1.2"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, enabled),
            "Plan", schema, new SchemaDefinition(schema, "Plan", [new FieldDefinition("Name", FieldDataType.String, false, null, 0)]),
            new ClassifierDefinition([], null, null, 0.5, null, null), new SchemaDocumentation());

    [Fact]
    public async Task Approve_is_refused_until_a_person_picks_the_schema()
    {
        var e = await Env.CreateAsync();

        var ex = await Assert.ThrowsAsync<ReviewDomainException>(e.ApproveAsync);

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Contains("Pick the schema", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ReviewStatus.InReview, e.Review.ReviewStatus);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SchemaReviewReason.CloseToBuiltIn)]
    [InlineData(SchemaReviewReason.BelowThreshold)]
    [InlineData(SchemaReviewReason.PickedByPerson)]
    public async Task Other_reasons_do_not_block_the_approval(SchemaReviewReason? reason)
    {
        var e = await Env.CreateAsync(reason);
        Assert.Equal(ReviewStatus.Approved, (await e.ApproveAsync()).ReviewStatus);
    }

    private static Task<ChooseReviewSchemaResponse> PickAsync(Env e, string schema, Guid? user = null) =>
        new ChooseReviewSchemaCommandHandler(e.Locks, e.Reviews, e.Drain, e.Documents, e.Packages)
            .Handle(new ChooseReviewSchemaCommand(Tenant, user ?? UserA, e.Review.Id, false, schema, ReviewRowVersion.Encode(e.Review.RowVersion)), default);

    [Fact]
    public async Task Picking_the_schema_already_used_keeps_the_review_and_allows_the_approval()
    {
        var e = await Env.CreateAsync();

        var r = await PickAsync(e, "Plan A");

        Assert.False(r.Reprocessing);
        var doc = await e.DocumentAsync();
        Assert.Equal(SchemaReviewReason.PickedByPerson, doc.ClassificationResult!.SchemaReview);
        Assert.Contains(doc.AuditTrail, a => a.Action.StartsWith(HistoryEventTypes.SchemaPicked, StringComparison.Ordinal));
        Assert.Equal(ReviewStatus.Approved, (await e.ApproveAsync()).ReviewStatus);
    }

    [Fact]
    public async Task Picking_another_schema_replaces_the_review_and_sends_the_document_to_be_matched_again()
    {
        var e = await Env.CreateAsync();

        var r = await PickAsync(e, "Plan B");

        Assert.True(r.Reprocessing);
        Assert.Equal(ReviewStatus.Superseded, e.Review.ReviewStatus);
        var doc = await e.DocumentAsync();
        Assert.Equal(("Plan B", "Plan B", 0.85m, DocumentStatus.Processing), (doc.SchemaName, doc.ClassificationResult!.MatchedSchema, doc.ClassificationConfidence, doc.Status));
        Assert.Equal(SchemaReviewReason.PickedByPerson, doc.ClassificationResult!.SchemaReview);
    }

    [Theory]
    [InlineData("Plan Off")]
    [InlineData("Plan Far")]
    [InlineData("Something else")]
    public async Task Only_an_enabled_close_schema_can_be_picked(string schema)
    {
        var e = await Env.CreateAsync();

        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => PickAsync(e, schema));

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Equal("Plan A", (await e.DocumentAsync()).SchemaName);
        Assert.Equal(ReviewStatus.InReview, e.Review.ReviewStatus);
    }

    [Fact]
    public async Task Picking_needs_the_review_lock()
    {
        var e = await Env.CreateAsync();
        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => PickAsync(e, "Plan B", UserB));
        Assert.Equal(ReviewFailureKind.LockNotHeld, ex.Kind);
    }

    [Fact]
    public async Task The_choice_lists_only_enabled_close_schemas_with_their_scores()
    {
        var e = await Env.CreateAsync();

        var choice = await SchemaChoice.DescribeAsync(await e.DocumentAsync(), e.Packages, default);

        Assert.True(choice!.MustPick);
        Assert.Equal([("Plan A", 90m, true), ("Plan B", 85m, false)], choice.Candidates.Select(c => (c.SchemaName, c.Score, c.Current)));
    }

    private static Task<BoldIdp.Contracts.Documents.DocumentClassificationDto?> OverrideAsync(Env e, string type, Guid? user = null) =>
        new BoldIdp.Application.Documents.OverrideDocumentClassificationCommandHandler(e.Documents,
                new BoldIdp.Application.Processing.DocumentSchemaResolver(new BoldIdp.Application.Processing.StaticSchemaMatchEngine(new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary())),
                null, e.Locks, e.Reviews, e.Drain)
            .Handle(new BoldIdp.Application.Documents.OverrideDocumentClassificationCommand(e.Review.DocumentId, type, "Wrong type", Tenant, (user ?? UserA).ToString()), default);

    [Fact]
    public async Task Changing_the_type_replaces_the_review_and_sends_the_document_to_be_matched_again()
    {
        var e = await Env.CreateAsync(null);

        await OverrideAsync(e, "Passport");

        Assert.Equal(ReviewStatus.Superseded, e.Review.ReviewStatus);
        var doc = await e.DocumentAsync();
        Assert.Equal(("Passport", "Passport Processing", "Passport Processing", DocumentStatus.Processing), (doc.DocumentType, doc.SchemaName, doc.MatchedSchema, doc.Status));
        // A type a person set is never approved automatically (ST-SCHSEL 5).
        Assert.Equal(SchemaReviewReason.PickedByPerson, doc.ClassificationResult!.SchemaReview);
    }

    [Fact]
    public async Task The_type_is_not_changed_while_another_person_holds_the_lock()
    {
        var e = await Env.CreateAsync(null);

        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => OverrideAsync(e, "Passport", Guid.NewGuid()));

        Assert.Equal((ReviewFailureKind.LockNotHeld, ReviewLockReasons.HeldByOther), (ex.Kind, ex.LockReason));
        Assert.Equal(ReviewStatus.InReview, e.Review.ReviewStatus);
        Assert.Equal(DocumentStatus.ReviewRequired, (await e.DocumentAsync()).Status);
    }

    [Fact]
    public async Task A_type_without_an_active_schema_is_refused_and_changes_nothing()
    {
        var e = await Env.CreateAsync(null);

        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => OverrideAsync(e, "Contract"));

        Assert.Contains("no active schema for the type \"Contract\"", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ReviewStatus.InReview, e.Review.ReviewStatus);
        Assert.Equal(("Plan", DocumentStatus.ReviewRequired), ((await e.DocumentAsync()).DocumentType, (await e.DocumentAsync()).Status));
    }

    [Theory]
    [InlineData(DocumentStatus.Completed)]
    [InlineData(DocumentStatus.Rejected)]
    [InlineData(DocumentStatus.Failed)]
    [InlineData(DocumentStatus.Processing)]
    public async Task The_type_of_a_document_that_is_not_in_review_is_not_changed(DocumentStatus status)
    {
        var e = await Env.CreateAsync(null);
        var doc = await e.DocumentAsync();
        doc.Status = status;
        await e.Documents.UpsertAsync(doc);

        var ex = await Assert.ThrowsAsync<DocumentLifecycleException>(() => OverrideAsync(e, "Passport"));

        Assert.Contains("only be changed while the document is in review", ex.Message, StringComparison.Ordinal);
        Assert.Equal(("Plan", status), ((await e.DocumentAsync()).DocumentType, (await e.DocumentAsync()).Status));
    }
}
