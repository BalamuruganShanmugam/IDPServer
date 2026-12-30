using BoldIdp.Application.Reviews;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Repositories.InMemory;
using BoldIdp.UnitTests.Reviews.Audit;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;
using FieldDefinition = BoldIdp.Domain.SchemaPackages.FieldDefinition;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Work item 0001: a number field of the schema (single or table column) refuses text that is not a number, on save and on approve.</summary>
public sealed class ReviewTypeCheckTests
{
    private static readonly SchemaDefinition Schema = new("Orders", "Order",
    [
        new("Customer", FieldDataType.String, false, null, 0),
        new("TotalAmount", FieldDataType.Number, false, null, 1),
        new("OrderDate", FieldDataType.Date, false, null, 3),
        new("Items", FieldDataType.Table, false, null, 2, children: [new("Name", FieldDataType.String, false, null, 0), new("UnitPrice", FieldDataType.Decimal, false, null, 1)]),
    ]);

    private sealed class NoSystemPackages : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private sealed class Schemas : IExtractionSchemaService
    {
        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) => Task.FromResult<ExtractionSchema?>(null);
    }

    private sealed class Env
    {
        public readonly InMemoryReviewRepository Reviews = new();
        public readonly InMemoryReviewAuditRepository Audit = new();
        public readonly InMemorySchemaPackageRepository Packages = new(new NoSystemPackages());
        public ReviewEventDrain Drain = null!;
        public ReviewLockService Locks = null!;
        public Review Review = null!;

        public static async Task<Env> CreateAsync(params DocumentExtractionField[] fields)
        {
            var e = new Env();
            e.Drain = new ReviewEventDrain(e.Audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
            e.Locks = new ReviewLockService(new ReviewTenantGuard(e.Reviews, new PlaceholderReviewerRoleLookup()), e.Reviews, new ReviewLockOptions(), e.Drain);
            await e.Packages.AddAsync(new SchemaPackage(
                new PackageMetadata(new PackageId("p.orders"), new PackageVersion("1.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.TenantDefined, true),
                "Order", "Orders", Schema, new ClassifierDefinition([], null, null, 0.5, null, null), new SchemaDocumentation()));
            e.Review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "order.pdf", "Order", "Orders", "1.0", [ReviewReason.LowConfidence], fields, Now);
            await e.Reviews.SaveAsync(e.Review);
            await e.Locks.AcquireAsync(Tenant, e.Review.Id, UserA, false, default);
            return e;
        }

        public Task<SaveReviewDraftResponse> SaveAsync(DocumentExtractionField field, string value) =>
            new SaveReviewDraftCommandHandler(Locks, Reviews, Audit, Drain, packages: Packages)
                .Handle(new SaveReviewDraftCommand(Tenant, UserA, Review.Id, false, [new ModifiedFieldDto(field.Id, value)], null, ReviewRowVersion.Encode(Review.RowVersion)), default);

        public Task<ApproveReviewResponse> ApproveAsync(string? overrideReason = null) =>
            new ApproveReviewCommandHandler(Locks, Reviews, Audit, Drain, new Schemas(), packages: Packages)
                .Handle(new ApproveReviewCommand(Tenant, UserA, Review.Id, false, null, null, ReviewRowVersion.Encode(Review.RowVersion), OverrideReason: overrideReason, CanOverride: true), default);
    }

    private static DocumentExtractionField Value(string name, string value) => Field(name, value, 0.95m, FieldValidationStatus.Validated);

    [Fact]
    public async Task Saving_text_in_a_number_field_is_refused_with_a_clear_message_and_nothing_is_saved()
    {
        var total = Value("TotalAmount", "10.00");
        var e = await Env.CreateAsync(total);

        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.SaveAsync(total, "abc"));

        Assert.Equal((ReviewFailureKind.Validation, "Total Amount must be a number. \"abc\" is not a number."), (ex.Kind, ex.Message));
        Assert.Equal("10.00", e.Review.GetEffectiveFields().Single().FieldValue);
        var problem = ReviewProblemMapper.Map(ex, "/x", null);
        Assert.Equal(422, problem.Status);
        Assert.Equal(("fields[TotalAmount]", ex.Message, "NotANumber"), (problem.Errors!.Single().Field, problem.Errors!.Single().Message, problem.Errors!.Single().Code));
        await e.SaveAsync(total, "INR 1,250.50");
    }

    [Fact]
    public async Task A_number_column_of_a_table_is_checked_and_the_message_names_the_row()
    {
        var (first, second) = (Value("Items.UnitPrice", "1.00"), Value("Items.UnitPrice", "2.00"));
        var e = await Env.CreateAsync(first, second);

        var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.SaveAsync(second, "two"));

        Assert.Equal("Unit Price in row 2 must be a number. \"two\" is not a number.", ex.Message);
    }

    [Fact]
    public async Task Text_fields_and_empty_values_are_not_checked()
    {
        var (customer, total) = (Value("Customer", "ACME"), Value("TotalAmount", "10"));
        var e = await Env.CreateAsync(customer, total);
        await e.SaveAsync(customer, "abc");
        await e.SaveAsync(total, "");
    }

    [Fact]
    public async Task Approving_is_refused_while_a_number_field_holds_text_also_when_rules_are_overridden()
    {
        // The text was read from the document; nobody edited it.
        var total = Value("TotalAmount", "see note");
        var e = await Env.CreateAsync(total);

        foreach (var reason in new[] { null, "accepted" })
        {
            var ex = await Assert.ThrowsAsync<ReviewDomainException>(() => e.ApproveAsync(reason));
            Assert.Equal("Total Amount must be a number. \"see note\" is not a number.", ex.Message);
        }

        Assert.Equal(ReviewStatus.InReview, e.Review.ReviewStatus);
        await e.SaveAsync(total, "12.00");
        Assert.Equal(ReviewStatus.Approved, (await e.ApproveAsync()).ReviewStatus);
    }

    [Fact]
    public async Task The_form_shows_the_message_on_the_cell_before_saving()
    {
        var price = Value("Items.UnitPrice", "x1");
        var e = await Env.CreateAsync(price);

        var issue = Assert.Single(GetReviewWorkspaceQueryHandler.BuildValidation((await e.Packages.ListAsync())[0].Package, e.Review.GetEffectiveFields())!.Issues);

        Assert.Equal(("error", "Items.UnitPrice", 1), (issue.Severity, issue.SchemaPath, issue.RowIndex));
    }

    [Theory]
    [InlineData("1250")]
    [InlineData("-1,250.50")]
    [InlineData("+ 25,000.00")]
    [InlineData("1,25,000.00")]
    [InlineData("(300.00)")]
    [InlineData("45.00-")]
    [InlineData("$1,250.00")]
    [InlineData("-$5")]
    [InlineData("INR 5,534.20")]
    [InlineData("12.50 USD")]
    [InlineData("€12.600,00")]
    [InlineData("1 250,50")]
    [InlineData("12,5")]
    [InlineData("18%")]
    [InlineData(".5")]
    [InlineData("Rs. 500/-")]
    public void Numbers_as_written_on_documents_are_accepted(string value) => Assert.True(ReviewTypeCheck.IsNumber(value));

    [Theory]
    [InlineData("abc")]
    [InlineData("12abc")]
    [InlineData("abc 12")]
    [InlineData("1,200.00 library.")]
    [InlineData("INR")]
    [InlineData("-")]
    [InlineData("10 200.00 5")]
    [InlineData("1.2.3")]
    public void Anything_else_is_not_a_number(string value) => Assert.False(ReviewTypeCheck.IsNumber(value));

    [Fact]
    public async Task Text_in_a_date_field_is_refused_when_saving_and_approving()
    {
        var date = Value("OrderDate", "see note");
        var e = await Env.CreateAsync(date);

        var save = await Assert.ThrowsAsync<ReviewDomainException>(() => e.SaveAsync(date, "x"));
        var approve = await Assert.ThrowsAsync<ReviewDomainException>(() => e.ApproveAsync("accepted"));

        Assert.Equal(("Order Date must be a date. \"x\" is not a date.", "NotADate"), (save.Message, ReviewProblemMapper.Map(save, "/x", null).Errors!.Single().Code));
        Assert.Equal("Order Date must be a date. \"see note\" is not a date.", approve.Message);
        await e.SaveAsync(date, "2026-03-15");
        Assert.Equal(ReviewStatus.Approved, (await e.ApproveAsync()).ReviewStatus);
    }

    [Theory]
    [InlineData("2026-03-15")]
    [InlineData("15/03/2026")]
    [InlineData("03/15/2026")]
    [InlineData("15.03.26")]
    [InlineData("3/15/26")]
    [InlineData("15-Mar-2026")]
    [InlineData("15-Mar-26")]
    [InlineData("March 15, 2026")]
    [InlineData("Mar 15 2026")]
    [InlineData("15th March 2026")]
    [InlineData("1st of May 2026")]
    [InlineData("Sept 5, 2026")]
    [InlineData("Friday, 15 March 2026")]
    [InlineData("2026-03-15T10:30:00Z")]
    [InlineData("15/03/2026 10:30")]
    [InlineData("15/03/26 10:30")]
    [InlineData("15 Mar 2026, 10:30 AM")]
    [InlineData("20260315")]
    [InlineData("March 2026")]
    public void Dates_as_written_on_documents_are_accepted(string value) => Assert.True(ReviewTypeCheck.IsDate(value));

    [Theory]
    [InlineData("05/03/2026")]
    [InlineData("05/03/2026 10:30")]
    [InlineData("05/03/2026 10:30:00 PM")]
    public void A_time_after_the_date_does_not_swap_day_and_month(string value) =>
        Assert.Equal(new DateTime(2026, 3, 5), BoldIdp.Application.Integrations.FieldFormatter.ParseDate(value)!.Value.Date);

    [Theory]
    [InlineData("15/03/2026 25:99")]
    [InlineData("x")]
    [InlineData("abc")]
    [InlineData("15")]
    [InlineData("32/13/2026")]
    [InlineData("2026-02-30")]
    [InlineData("10:30")]
    [InlineData("Date: 2026-03-15")]
    [InlineData("15/03/2026 to 16/03/2026")]
    public void Anything_else_is_not_a_date(string value) => Assert.False(ReviewTypeCheck.IsDate(value));
}
