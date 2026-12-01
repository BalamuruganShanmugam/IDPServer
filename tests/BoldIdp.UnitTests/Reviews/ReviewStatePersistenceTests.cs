using System.Text.Json;
using BoldIdp.UnitTests.Reviews.Audit;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Infrastructure.Repositories.InMemory;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>IDP-RV-002 (explicit review state), IDP-RV-003 (approval on persisted state) and IDP-RV-005 (empty location metadata).</summary>
public sealed class ReviewStatePersistenceTests
{
    private static string StatusOf(Review r, Guid id) => r.GetEffectiveFields().Single(f => f.Id == id).ValidationStatus;

    private static string StateOf(Review r, Guid id) => GetReviewWorkspaceQueryHandler.ReviewState(r.GetEffectiveFields().Single(f => f.Id == id));

    private static FieldChange Validate(Guid id) => new(id, null, null, ReviewFieldAction.Validate);

    private static FieldChange Correct(Guid id, string? value) => new(id, value, null, ReviewFieldAction.Correct);

    // DueDate is the empty field in the shared fixture; declaring it required is what makes it block approval.
    private static readonly string[] DueRequired = ["DueDate"];

    private static void Save(Review r, params FieldChange[] changes) => r.SaveDraft(UserA, changes, null, LockDuration, Now);

    // ---------- RV-002: explicit state persistence ----------

    [Fact]
    public void Validate_Without_A_Value_Confirms_The_Field_And_Keeps_Its_Value()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Save(review, Validate(invoice.Id));

        var effective = review.GetEffectiveFields().Single(f => f.Id == invoice.Id);
        Assert.Equal("INV-1", effective.FieldValue);
        Assert.Equal("Validated", effective.ValidationStatus);
        Assert.Equal("Validated", StateOf(review, invoice.Id));
    }

    [Fact]
    public void Validated_State_Is_Stored_On_The_Draft_Not_Inferred()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Save(review, Validate(invoice.Id));

        var stored = review.DraftData!.Changes[invoice.Id];
        Assert.Equal(FieldValidationStatus.Validated, stored.State);
        Assert.Equal(ReviewFieldAction.Validate, stored.Action);
    }

    [Fact]
    public void Corrected_State_Is_Stored_And_Marks_The_Field_Modified()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Save(review, Correct(invoice.Id, "INV-9"));

        Assert.Equal(FieldValidationStatus.Modified, review.DraftData!.Changes[invoice.Id].State);
        Assert.Equal("Corrected", StateOf(review, invoice.Id));
        Assert.Equal("INV-9", review.GetEffectiveFields().Single(f => f.Id == invoice.Id).FieldValue);
    }

    [Fact]
    public void Explicit_Correct_Back_To_The_Original_Value_Stays_Corrected_And_Is_Not_Reverted()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        Save(review, Correct(invoice.Id, "INV-9"));

        Save(review, Correct(invoice.Id, invoice.FieldValue));

        // IDP-RV-002: an explicit action is never silently turned back into NeedsReview by comparing values.
        Assert.Contains(invoice.Id, review.DraftData!.Changes.Keys);
        Assert.NotEqual("NeedsReview", StatusOf(review, invoice.Id));
    }

    [Fact]
    public void Validate_After_A_Correction_Keeps_The_Correction_And_Stays_Corrected()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        Save(review, Correct(invoice.Id, "INV-9"));

        Save(review, Validate(invoice.Id));

        Assert.Equal("INV-9", review.GetEffectiveFields().Single(f => f.Id == invoice.Id).FieldValue);
        Assert.Equal("Corrected", StateOf(review, invoice.Id));
    }

    [Fact]
    public void Validate_Carrying_A_Different_Value_Is_Rejected_Without_Changing_Anything()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        var ex = Assert.Throws<ReviewDomainException>(() => Save(review, new FieldChange(invoice.Id, "OTHER", null, ReviewFieldAction.Validate)));

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.Null(review.DraftData);
    }

    [Fact]
    public void Validate_On_A_Field_With_No_Value_Is_Rejected()
    {
        var review = InReview();
        var due = review.OriginalFields.Single(f => f.FieldName == "DueDate");

        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() => Save(review, Validate(due.Id))).Kind);
    }

    [Fact]
    public void Correct_Without_A_Value_Is_Rejected()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Assert.Equal(ReviewFailureKind.Validation, Assert.Throws<ReviewDomainException>(() => Save(review, Correct(invoice.Id, null))).Kind);
    }

    [Fact]
    public void Correct_To_An_Empty_Value_Is_Stored_As_Missing()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Save(review, Correct(invoice.Id, string.Empty));

        Assert.Equal("Missing", StatusOf(review, invoice.Id));
        Assert.Equal("Missing", StateOf(review, invoice.Id));
    }

    [Fact]
    public void Legacy_Change_Without_An_Action_Behaves_As_Before()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");

        Save(review, new FieldChange(invoice.Id, invoice.FieldValue));
        Assert.Equal("Validated", StatusOf(review, invoice.Id));

        Save(review, new FieldChange(invoice.Id, "INV-2"));
        Assert.Equal("Modified", StatusOf(review, invoice.Id));

        Save(review, new FieldChange(invoice.Id, invoice.FieldValue));
        Assert.Equal("NeedsReview", StatusOf(review, invoice.Id));
    }

    [Fact]
    public void Explicit_State_Survives_Reload_From_The_Stored_Draft()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        Save(review, Validate(invoice.Id));

        // "Reload": read everything again from the stored aggregate only.
        var reloadedStatus = StatusOf(review, invoice.Id);
        var reloadedState = StateOf(review, invoice.Id);
        var reloadedSummary = review.GetSummary();

        Assert.Equal("Validated", reloadedStatus);
        Assert.Equal("Validated", reloadedState);
        Assert.Equal(0, reloadedSummary.IssueCount - review.OriginalFields.Count(f => f.FieldName == "DueDate"));
    }

    // ---------- RV-003: approval operates on persisted state ----------

    [Fact]
    public void Approval_Is_Blocked_Until_Every_NeedsReview_Field_Is_Persisted_As_Validated()
    {
        var review = InReview();
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        var due = review.OriginalFields.Single(f => f.FieldName == "DueDate");

        Assert.Equal(2, review.GetApprovalBlockers(DueRequired).Count);

        Save(review, Validate(invoice.Id));
        var remaining = Assert.Single(review.GetApprovalBlockers(DueRequired));
        Assert.Equal("DueDate", remaining.FieldName);

        Save(review, Correct(due.Id, "2026-11-01"));
        Assert.Empty(review.GetApprovalBlockers(DueRequired));
    }

    [Fact]
    public void Approve_Succeeds_After_Validation_Was_Persisted_Without_Sending_Anything_In_The_Approve_Body()
    {
        var review = InReview();
        Save(review, review.OriginalFields
            .Where(f => ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) != FieldValidationStatus.Validated)
            .Select(f => string.IsNullOrEmpty(f.FieldValue) ? Correct(f.Id, "filled") : Validate(f.Id))
            .ToArray());

        review.Approve(UserA, null, null, DueRequired, Now);

        Assert.Equal(ReviewStatus.Approved, review.ReviewStatus);
    }

    [Fact]
    public void Approve_Is_Blocked_When_The_Server_Holds_NeedsReview_Even_If_A_Client_Thinks_It_Is_Done()
    {
        var review = InReview();

        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, Array.Empty<string>(), Now));

        Assert.Equal(ReviewFailureKind.Validation, ex.Kind);
        Assert.NotEmpty(ex.UnresolvedFields);
    }

    [Fact]
    public void Approval_Blockers_Match_What_Approve_Enforces()
    {
        var review = InReview();
        var advertised = review.GetApprovalBlockers(DueRequired).Select(b => b.FieldName).OrderBy(n => n).ToArray();

        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, DueRequired, Now));

        Assert.Equal(advertised, ex.UnresolvedFields.Select(b => b.FieldName).OrderBy(n => n).ToArray());
    }

    [Fact]
    public void Blockers_Distinguish_Required_From_Optional_And_NoValue_From_NeedsReview()
    {
        var review = InReview();

        var blockers = review.GetApprovalBlockers(new[] { "DueDate" });

        var due = blockers.Single(b => b.FieldName == "DueDate");
        Assert.True(due.Required);
        Assert.False(due.HasValue);
        var invoice = blockers.Single(b => b.FieldName == "InvoiceNumber");
        Assert.False(invoice.Required);
        Assert.True(invoice.HasValue);
    }

    [Fact]
    public void Approval_Dto_Reports_Server_Verdict_And_Remaining_Count()
    {
        var review = InReview();

        var dto = ReviewApprovalDto.From(review.GetApprovalBlockers(DueRequired));

        Assert.False(dto.CanApprove);
        Assert.Equal(2, dto.RemainingCount);
        Assert.Contains(dto.Blockers, b => b.FieldName == "DueDate" && b.Reason == "NoValue");
        Assert.Contains(dto.Blockers, b => b.FieldName == "InvoiceNumber" && b.Reason == "NeedsReview");

        Save(review, Validate(review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber").Id), Correct(review.OriginalFields.Single(f => f.FieldName == "DueDate").Id, "2026-11-01"));
        var done = ReviewApprovalDto.From(review.GetApprovalBlockers(DueRequired));
        Assert.True(done.CanApprove);
        Assert.Equal(0, done.RemainingCount);
        Assert.Empty(done.Blockers);
    }

    [Fact]
    public void Approval_Problem_Details_Still_Carry_The_ReviewIncomplete_Code()
    {
        var review = InReview();
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, Array.Empty<string>(), Now));

        var problem = ReviewProblemMapper.Map(ex, "/api/v1/reviews/x/approve", null);

        Assert.Equal(422, problem.Status);
        Assert.Equal("ReviewIncomplete", problem.Extensions["code"]);
    }

    // ---------- RV-005: location metadata ----------

    [Fact]
    public void Empty_Location_Object_Is_Treated_As_No_Region_And_Passes_Validation()
    {
        var result = new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), "v", new LocationMetadata()));

        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.ErrorMessage)));
    }

    [Fact]
    public void Empty_Location_Object_Is_Not_Stored()
    {
        var changes = BoldIdp.Application.Reviews.Drafts.ReviewFieldChangeMapper.ToChanges(new[] { new ModifiedFieldDto(Guid.NewGuid(), "v", new LocationMetadata()) });

        Assert.Null(Assert.Single(changes).LocationMetadata);
    }

    [Fact]
    public void Real_Location_Region_Is_Still_Validated_And_Stored()
    {
        var good = new LocationMetadata { PageNumber = 1, X = 1, Y = 2, Width = 3, Height = 4 };
        Assert.True(new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), "v", good)).IsValid);

        var changes = BoldIdp.Application.Reviews.Drafts.ReviewFieldChangeMapper.ToChanges(new[] { new ModifiedFieldDto(Guid.NewGuid(), "v", good) });
        Assert.NotNull(Assert.Single(changes).LocationMetadata);
    }

    [Fact]
    public void Partly_Filled_Location_Still_Fails_With_A_Field_Specific_Message()
    {
        var result = new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), "v", new LocationMetadata { PageNumber = 1, Width = 0, Height = 5 }));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("locationMetadata.width"));
        Assert.DoesNotContain(result.Errors, e => e.ErrorMessage.Contains("locationMetadata.pageNumber"));
    }

    [Fact]
    public void Negative_Coordinates_Still_Fail()
    {
        var result = new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), "v", new LocationMetadata { PageNumber = 1, X = -1, Width = 2, Height = 2 }));

        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("locationMetadata.x"));
    }

    // ---------- contract ----------

    [Fact]
    public void Action_Is_Accepted_On_The_Wire_As_A_String_And_Unknown_Properties_Are_Still_Rejected()
    {
        var ok = JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + Guid.NewGuid() + "\",\"action\":\"Validate\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(ReviewFieldAction.Validate, ok!.Action);
        Assert.Null(ok.FieldValue);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + Guid.NewGuid() + "\",\"reviewAction\":\"Validate\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void Unknown_Action_Value_Is_Rejected_On_The_Wire()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + Guid.NewGuid() + "\",\"action\":\"Nope\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void Correct_Without_FieldValue_Fails_Request_Validation_With_A_Clear_Message()
    {
        var result = new ModifiedFieldValidator().Validate(new ModifiedFieldDto(Guid.NewGuid(), null, null, ReviewFieldAction.Correct));

        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("fieldValue is required unless action is Validate"));
    }

    // ---------- RV-003: one blocker description across draft response, workspace and the approve 422 ----------

    private sealed class RequiredSchema(params string[] required) : IExtractionSchemaService
    {
        public Task<ExtractionSchema?> GetSchemaAsync(string documentType, CancellationToken ct) =>
            Task.FromResult<ExtractionSchema?>(new ExtractionSchema { DocumentType = documentType, Fields = required.Select(n => new FieldDefinition { Name = n, Required = true }).ToList() });
    }

    [Fact]
    public void Blocker_Wording_Distinguishes_Required_From_Optional_Fields()
    {
        var requiredNoValue = new UnresolvedRequiredField("DueDate", false, true);
        var requiredReview = new UnresolvedRequiredField("InvoiceNumber", true, true);
        var optionalReview = new UnresolvedRequiredField("Memo", true, false);

        Assert.Equal("Required field has no value.", ApprovalBlocker.Message(requiredNoValue));
        Assert.Equal("Required field still needs review.", ApprovalBlocker.Message(requiredReview));
        Assert.Equal("Field still needs review before the review can be approved.", ApprovalBlocker.Message(optionalReview));
        Assert.DoesNotContain("Required", ApprovalBlocker.Message(optionalReview));

        Assert.Equal("NoValue", ApprovalBlocker.Reason(requiredNoValue));
        Assert.Equal("NeedsReview", ApprovalBlocker.Reason(requiredReview));
        Assert.Equal("NeedsReview", ApprovalBlocker.Reason(optionalReview));
    }

    [Fact]
    public void The_Approve_422_Names_Optional_Blockers_Honestly_And_Carries_The_Workspace_Blocker_Facts()
    {
        var review = InReview();
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, ["InvoiceNumber"], Now));

        var problem = ReviewProblemMapper.Map(ex, "/api/v1/reviews/x/approve", "corr");

        Assert.Equal("ReviewIncomplete", problem.Extensions["code"]);
        var required = Assert.Single(problem.Errors!, e => e.Field == "fields[InvoiceNumber]");
        Assert.Equal("Required field still needs review.", required.Message);
        Assert.Equal("MissingRequiredField", required.Code);

        var workspace = ReviewApprovalDto.From(review.GetApprovalBlockers(["InvoiceNumber"]));
        var blockers = (System.Collections.IEnumerable)problem.Extensions["blockers"]!;
        var names = blockers.Cast<object>().Select(b => (string)b.GetType().GetProperty("fieldName")!.GetValue(b)!).OrderBy(n => n).ToArray();
        Assert.Equal(workspace.Blockers.Select(b => b.FieldName).OrderBy(n => n).ToArray(), names);
    }

    [Fact]
    public void The_Approve_422_Does_Not_Call_An_Optional_Field_Required()
    {
        var review = InReview(
            Field("InvoiceNumber", "INV-1", 0.95m, FieldValidationStatus.Validated),
            Field("Memo", "see attached", 0.40m, FieldValidationStatus.NeedsReview));
        var ex = Assert.Throws<ReviewDomainException>(() => review.Approve(UserA, null, null, ["InvoiceNumber"], Now));

        var problem = ReviewProblemMapper.Map(ex, "/api/v1/reviews/x/approve", "corr");

        var optional = review.GetApprovalBlockers(["InvoiceNumber"]).Where(b => !b.Required).Select(b => b.FieldName).ToList();
        Assert.NotEmpty(optional);
        foreach (var name in optional)
        {
            var error = Assert.Single(problem.Errors!, e => e.Field == $"fields[{name}]");
            Assert.DoesNotContain("Required field", error.Message);
        }
    }

    [Fact]
    public async Task Draft_Response_Carries_The_Approval_Verdict_From_The_Same_Rule_As_Approve()
    {
        var repo = new InMemoryReviewRepository();
        var audit = new InMemoryReviewAuditRepository();
        var drain = new ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        var locks = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions(), drain);
        var handler = new SaveReviewDraftCommandHandler(locks, repo, audit, drain, null, new RequiredSchema("InvoiceNumber", "DueDate"));
        var review = NewReview();
        await repo.SaveAsync(review);
        await locks.AcquireAsync(review.TenantId, review.Id, UserA, false, default);
        var invoice = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        var due = review.OriginalFields.Single(f => f.FieldName == "DueDate");
        string Rv() => ReviewRowVersion.Encode(review.RowVersion);

        var first = await handler.Handle(new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, [new ModifiedFieldDto(invoice.Id, null, null, ReviewFieldAction.Validate)], null, Rv()), default);

        Assert.NotNull(first.Approval);
        Assert.False(first.Approval!.CanApprove);
        var remaining = Assert.Single(first.Approval.Blockers);
        Assert.Equal("DueDate", remaining.FieldName);
        Assert.Equal("NoValue", remaining.Reason);
        Assert.True(remaining.Required);
        Assert.Equal(review.GetApprovalBlockers(["InvoiceNumber", "DueDate"]).Count, first.Approval.RemainingCount);

        var second = await handler.Handle(new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, [new ModifiedFieldDto(due.Id, "2026-11-01", null, ReviewFieldAction.Correct)], null, Rv()), default);

        Assert.True(second.Approval!.CanApprove);
        Assert.Equal(0, second.Approval.RemainingCount);
        Assert.Empty(second.Approval.Blockers);
    }

    [Fact]
    public async Task Draft_Response_Has_No_Approval_Block_When_No_Schema_Service_Is_Available()
    {
        var repo = new InMemoryReviewRepository();
        var audit = new InMemoryReviewAuditRepository();
        var drain = new ReviewEventDrain(audit, new InMemoryReviewEventPublisher(), TestIntegrity.Service);
        var locks = new ReviewLockService(new ReviewTenantGuard(repo, new PlaceholderReviewerRoleLookup()), repo, new ReviewLockOptions(), drain);
        var handler = new SaveReviewDraftCommandHandler(locks, repo, audit, drain);
        var review = NewReview();
        await repo.SaveAsync(review);
        await locks.AcquireAsync(review.TenantId, review.Id, UserA, false, default);

        var response = await handler.Handle(new SaveReviewDraftCommand(review.TenantId, UserA, review.Id, false, null, "n", ReviewRowVersion.Encode(review.RowVersion)), default);

        Assert.Null(response.Approval);
    }
}
