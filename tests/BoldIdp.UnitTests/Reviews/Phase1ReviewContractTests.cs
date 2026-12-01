using System.Text.Json;
using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Phase 1 hotfixes: IDP-RV-001 (strict, documented contract), IDP-RV-004 (no silent value loss) and IDP-OB-001 (review logs).</summary>
public sealed class Phase1ReviewContractTests
{
    private sealed class NoSchema : IExtractionSchemaService
    {
        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) => Task.FromResult<ExtractionSchema?>(null);
    }

    private sealed class Env
    {
        public readonly InMemoryReviewRepository Repo = new();
        public readonly Phase1ExtractionTests.CapturingLogger<SaveReviewDraftCommandHandler> DraftLog = new();
        public readonly Phase1ExtractionTests.CapturingLogger<ApproveReviewCommandHandler> ApproveLog = new();
        public readonly Phase1ExtractionTests.CapturingLogger<RejectReviewCommandHandler> RejectLog = new();
        public readonly SaveReviewDraftCommandHandler Draft;
        public readonly ApproveReviewCommandHandler Approve;
        public readonly RejectReviewCommandHandler Reject;
        public readonly ReviewLockService Locks;

        public Env()
        {
            var audit = new InMemoryReviewAuditRepository();
            var drain = new ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
            Locks = new ReviewLockService(new ReviewTenantGuard(Repo, new PlaceholderReviewerRoleLookup()), Repo, new ReviewLockOptions(), drain);
            Draft = new SaveReviewDraftCommandHandler(Locks, Repo, audit, drain, DraftLog);
            Approve = new ApproveReviewCommandHandler(Locks, Repo, audit, drain, new NoSchema(), null, ApproveLog);
            Reject = new RejectReviewCommandHandler(Locks, Repo, audit, drain, null, RejectLog);
        }

        public async Task<Review> SeedLockedAsync()
        {
            var review = NewReview();
            await Repo.SaveAsync(review);
            await Locks.AcquireAsync(review.TenantId, review.Id, UserA, false, default);
            return review;
        }

        public static string Rv(Review r) => ReviewRowVersion.Encode(r.RowVersion);
    }

    // ---------- IDP-RV-001: strict contract, documented, with the action property ----------

    [Fact]
    public void ReviewAction_Is_Rejected_Because_The_Contract_Stays_Strict()
    {
        var json = "{\"fieldId\":\"" + Guid.NewGuid() + "\",\"fieldValue\":\"x\",\"locationMetadata\":{},\"reviewAction\":\"Validate\"}";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>(json));
    }

    [Fact]
    public void The_Supported_Property_Is_Action_And_Arbitrary_Properties_Are_Rejected()
    {
        var id = Guid.NewGuid();

        var dto = JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + id + "\",\"action\":\"Validate\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(ReviewFieldAction.Validate, dto!.Action);
        Assert.Null(dto.FieldValue);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + id + "\",\"fieldValue\":\"x\",\"anything\":1}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void An_Unknown_Action_Value_Is_Rejected()
    {
        var id = Guid.NewGuid();

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + id + "\",\"action\":\"Approve\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void The_Contract_Is_Documented_On_The_Dto()
    {
        var xml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "BoldIdp.Application", "Reviews", "Contracts", "ReviewContracts.cs"));
        var start = xml.IndexOf("public sealed record ModifiedFieldDto", StringComparison.Ordinal);
        var doc = xml[Math.Max(0, start - 1200)..start];

        Assert.Contains("reviewAction", doc);
        Assert.Contains("rejected", doc);
        Assert.Contains("Validate", doc);
        Assert.Contains("Correct", doc);
        Assert.Contains("empty string", doc);
    }

    // ---------- IDP-RV-004: null never erases a value ----------

    [Fact]
    public void Null_FieldValue_Without_An_Action_Fails_Request_Validation()
    {
        var result = new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorCode == "Required" && e.ErrorMessage.Contains("fieldValue is required"));
    }

    [Fact]
    public void Null_FieldValue_Is_Valid_Only_With_The_Validate_Action()
    {
        Assert.True(new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), null, null, ReviewFieldAction.Validate)).IsValid);
        Assert.False(new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), null, null, ReviewFieldAction.Correct)).IsValid);
    }

    [Fact]
    public void An_Empty_String_Is_Still_Allowed_To_Clear_A_Field_On_Purpose()
    {
        Assert.True(new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), string.Empty)).IsValid);
    }

    [Fact]
    public void Domain_Rejects_A_Null_Value_Without_An_Action_And_Keeps_The_Existing_Value()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        var ex = Assert.Throws<ReviewDomainException>(() =>
            review.SaveDraft(UserA, new[] { new FieldChange(invoice.Id, null) }, null, LockDuration, Now));

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Contains("fieldValue", ex.Message);
        Assert.Equal("INV-1", review.GetEffectiveFields().Single(f => f.Id == invoice.Id).FieldValue);
        Assert.Null(review.DraftData);
    }

    [Fact]
    public async Task Handler_Does_Not_Erase_The_Field_When_The_Value_Is_Missing()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        await Assert.ThrowsAsync<ReviewDomainException>(() => env.Draft.Handle(
            new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, new[] { new ModifiedFieldDto(invoice.Id, null) }, null, Env.Rv(review)), default));

        var stored = (await env.Repo.GetAsync(review.TenantId, review.Id))!;
        Assert.Equal("INV-1", stored.GetEffectiveFields().Single(f => f.Id == invoice.Id).FieldValue);
    }

    [Fact]
    public async Task Validate_Without_A_Value_Preserves_The_Existing_Value()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        await env.Draft.Handle(
            new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, new[] { new ModifiedFieldDto(invoice.Id, null, null, ReviewFieldAction.Validate) }, null, Env.Rv(review)), default);

        var effective = (await env.Repo.GetAsync(review.TenantId, review.Id))!.GetEffectiveFields().Single(f => f.Id == invoice.Id);
        Assert.Equal("INV-1", effective.FieldValue);
        Assert.Equal("Validated", effective.ValidationStatus);
    }

    [Fact]
    public void Clearing_A_Field_Requires_An_Explicit_Empty_String()
    {
        var review = InReview();
        var vendor = review.OriginalFields.Single(f => f.FieldName == "VendorName");

        review.SaveDraft(UserA, new[] { new FieldChange(vendor.Id, string.Empty) }, null, LockDuration, Now);

        var effective = review.GetEffectiveFields().Single(f => f.Id == vendor.Id);
        Assert.Equal(string.Empty, effective.FieldValue);
        Assert.NotEqual("Validated", effective.ValidationStatus);
    }

    // ---------- IDP-OB-001: review logs ----------

    [Fact]
    public async Task Draft_Save_Is_Logged_With_Review_And_Document_Ids()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        await env.Draft.Handle(
            new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, new[] { new ModifiedFieldDto(invoice.Id, "INV-2") }, null, Env.Rv(review)), default);

        var entry = Assert.Single(env.DraftLog.Entries, e => e.Level == LogLevel.Information);
        Assert.StartsWith("Review draft saved", entry.Text);
        Assert.Contains(review.Id.ToString(), entry.Text);
        Assert.Contains(review.DocumentId.ToString(), entry.Text);
        Assert.Contains(UserA.ToString(), entry.Text);
    }

    [Fact]
    public async Task A_Rejected_Draft_Is_Not_Logged_As_Saved()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();

        await Assert.ThrowsAsync<ReviewDomainException>(() => env.Draft.Handle(
            new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, new[] { new ModifiedFieldDto(Guid.NewGuid(), "x") }, null, Env.Rv(review)), default));

        Assert.Empty(env.DraftLog.Entries);
    }

    [Fact]
    public async Task Approve_Is_Logged()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();

        await env.Approve.Handle(
            new ApproveReviewCommand(review.TenantId, UserA, review.Id, false, ResolveAll(review).Select(c => new ModifiedFieldDto(c.FieldId, c.FieldValue)).ToArray(), null, Env.Rv(review)), default);

        var entry = Assert.Single(env.ApproveLog.Entries, e => e.Level == LogLevel.Information);
        Assert.StartsWith("Review approved", entry.Text);
        Assert.Contains(review.Id.ToString(), entry.Text);
        Assert.Contains(review.DocumentId.ToString(), entry.Text);
    }

    [Fact]
    public async Task A_Blocked_Approval_Is_Not_Logged_As_Approved()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();

        await Assert.ThrowsAsync<ReviewDomainException>(() => env.Approve.Handle(
            new ApproveReviewCommand(review.TenantId, UserA, review.Id, false, null, null, Env.Rv(review)), default));

        Assert.Empty(env.ApproveLog.Entries);
    }

    [Fact]
    public async Task Reject_Is_Logged_With_Reason()
    {
        var env = new Env();
        var review = await env.SeedLockedAsync();

        await env.Reject.Handle(new RejectReviewCommand(review.TenantId, UserA, review.Id, false, "Unreadable", "bad scan", true, Env.Rv(review)), default);

        Assert.Equal(ReviewStatus.Rejected, (await env.Repo.GetAsync(review.TenantId, review.Id))!.ReviewStatus);
        var entry = Assert.Single(env.RejectLog.Entries, e => e.Level == LogLevel.Information);
        Assert.StartsWith("Review rejected", entry.Text);
        Assert.Contains(review.Id.ToString(), entry.Text);
        Assert.Contains("Unreadable", entry.Text);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "BoldIdp.Application")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
