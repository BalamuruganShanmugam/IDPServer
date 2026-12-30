using BoldIdp.Application.Documents;
using BoldIdp.Application;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Audit;

/// <summary>Phase 1-5: structured field changes in document history, reviewer-intent events beside FieldModified, ExportGenerated for manual exports.</summary>
public sealed class FieldReviewAuditTests
{
    private static Review Started(out DocumentExtractionField needsReview, out DocumentExtractionField valid)
    {
        var review = InReview();
        needsReview = review.OriginalFields.Single(f => f.FieldName == "InvoiceNumber");
        valid = review.OriginalFields.Single(f => f.FieldName == "VendorName");
        return review;
    }

    [Fact]
    public void Confirming_An_Unchanged_Value_Raises_FieldValidated_And_Keeps_FieldModified()
    {
        var review = Started(out var invoice, out _);
        review.SaveDraft(UserA, new[] { new FieldChange(invoice.Id, invoice.FieldValue) }, null, LockDuration, Now);

        var validated = Assert.Single(review.DomainEvents.OfType<FieldValidated>());
        Assert.Equal(invoice.Id, validated.FieldId);
        Assert.Equal(validated.BeforeValue, validated.AfterValue);
        Assert.Equal("NeedsReview", validated.BeforeStatus);
        Assert.Equal("Validated", validated.AfterStatus);
        Assert.Single(review.DomainEvents.OfType<FieldModified>());
        Assert.Empty(review.DomainEvents.OfType<FieldCorrected>());
    }

    [Fact]
    public void Changing_A_Value_Raises_FieldCorrected_And_Keeps_FieldModified()
    {
        var review = Started(out var invoice, out _);
        review.SaveDraft(UserA, new[] { new FieldChange(invoice.Id, "787.50") }, null, LockDuration, Now);

        var corrected = Assert.Single(review.DomainEvents.OfType<FieldCorrected>());
        Assert.Equal("INV-1", corrected.BeforeValue);
        Assert.Equal("787.50", corrected.AfterValue);
        Assert.Equal("Modified", corrected.AfterStatus);
        Assert.Single(review.DomainEvents.OfType<FieldModified>());
        Assert.Empty(review.DomainEvents.OfType<FieldValidated>());
    }

    [Fact]
    public void Approve_Raises_Intent_Events_For_Fields_Supplied_On_The_Request()
    {
        var review = Started(out var invoice, out _);
        review.Approve(UserA, new[] { new FieldChange(invoice.Id, "INV-9") }, null, Array.Empty<string>(), Now);
        Assert.Single(review.DomainEvents.OfType<FieldCorrected>(), e => e.FieldId == invoice.Id);
    }

    [Fact]
    public void Untouched_Fields_Raise_No_Field_Events()
    {
        var review = Started(out var invoice, out var vendor);
        review.SaveDraft(UserA, new[] { new FieldChange(invoice.Id, "INV-2") }, null, LockDuration, Now);
        Assert.Single(review.DomainEvents.OfType<FieldCorrected>());
        Assert.Single(review.DomainEvents.OfType<FieldModified>());
        Assert.Empty(review.DomainEvents.OfType<FieldValidated>());
        Assert.DoesNotContain(review.DomainEvents.OfType<FieldCorrected>(), e => e.FieldId == vendor.Id);
    }

    [Fact]
    public void Mapper_Writes_The_Same_Field_Metadata_For_All_Three_Field_Events()
    {
        var id = Guid.NewGuid();
        var a = ReviewAuditMapper.ToAudit(new FieldModified(Guid.NewGuid(), Tenant, UserA, id, "Tax", "700", "787.50", "NeedsReview", "Modified", null, null, Now), "c");
        var b = ReviewAuditMapper.ToAudit(new FieldCorrected(Guid.NewGuid(), Tenant, UserA, id, "Tax", "700", "787.50", "NeedsReview", "Modified", null, null, Now), "c");
        var c = ReviewAuditMapper.ToAudit(new FieldValidated(Guid.NewGuid(), Tenant, UserA, id, "Tax", "700", "700", "NeedsReview", "Validated", null, null, Now), "c");
        Assert.All(new[] { a, b, c }, x => Assert.Equal(id, x.FieldId));
        Assert.Equal(a.Metadata.Keys.OrderBy(k => k), b.Metadata.Keys.OrderBy(k => k));
        Assert.Equal(a.Metadata.Keys.OrderBy(k => k), c.Metadata.Keys.OrderBy(k => k));
    }

    [Fact]
    public void Catalogue_Knows_The_New_Events_So_History_Does_Not_Drop_Them()
    {
        Assert.Equal("Field Validated", HistoryEventTypes.Catalogue[HistoryEventTypes.FieldValidated].Label);
        Assert.Equal("Field Corrected", HistoryEventTypes.Catalogue[HistoryEventTypes.FieldCorrected].Label);
        Assert.Equal(HistoryCategories.Review, HistoryEventTypes.Catalogue[HistoryEventTypes.FieldCorrected].Category);
        Assert.True(HistoryEventTypes.Catalogue.ContainsKey(HistoryEventTypes.FieldModified));
    }

    [Fact]
    public async Task Document_Fields_Return_The_Values_Of_The_Review_With_Confidence_As_A_Percentage()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var review = NewReview();
        await docs.UpsertAsync(new DocumentContext { Id = review.DocumentId, TenantId = DefaultTenant.Id, Status = DocumentStatus.ReviewRequired });
        var reviews = new InMemoryReviewRepository();
        await reviews.SaveAsync(review);
        var handlers = new RepositoryInvestigationHandlers(docs, new InMemoryDocumentExtractionRepository(docs), reviews, new InMemoryReviewAuditRepository(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RepositoryInvestigationHandlers>.Instance);

        var fields = await handlers.Handle(new GetDocumentFieldsQuery(review.DocumentId, DefaultTenant.Id), default) ?? throw new InvalidOperationException();

        var expected = review.GetEffectiveFields().Where(f => !string.IsNullOrWhiteSpace(f.FieldValue)).ToDictionary(f => f.Id);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, fields.Count);
        Assert.All(fields, f => Assert.Equal((expected[f.FieldId].FieldValue, Math.Round((double)expected[f.FieldId].Confidence * 100, 1)), (f.FieldValue, f.Confidence)));
    }

    [Fact]
    public async Task Document_History_Returns_Structured_FieldChanges_And_Keeps_AdditionalMetadata()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var review = NewReview();
        var field = review.OriginalFields[0];
        await docs.UpsertAsync(new DocumentContext { Id = review.DocumentId, TenantId = DefaultTenant.Id, Status = DocumentStatus.ReviewRequired });
        var audits = new[]
        {
            Signed(review, nameof(FieldCorrected), field.Id, "InvoiceNumber", "700", "787.50"),
            Signed(review, nameof(FieldModified), field.Id, "InvoiceNumber", "700", "787.50"),
            Signed(review, nameof(ReviewDraftSaved), null, null, null, null)
        };

        var reviews = new InMemoryReviewRepository();
        await reviews.SaveAsync(review);
        var reviewAudits = new InMemoryReviewAuditRepository();
        foreach (var a in audits) await reviewAudits.StoreAuditAsync(a);
        var handlers = new RepositoryInvestigationHandlers(docs, new InMemoryDocumentExtractionRepository(docs), reviews, reviewAudits,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RepositoryInvestigationHandlers>.Instance);

        var history = await handlers.Handle(new GetDocumentHistoryQuery(review.DocumentId, DefaultTenant.Id), default) ?? throw new InvalidOperationException();

        foreach (var type in new[] { nameof(FieldCorrected), nameof(FieldModified) })
        {
            var e = history.Single(h => h.EventType == type);
            var change = Assert.Single(e.FieldChanges);
            Assert.Equal(field.Id, change.FieldId);
            Assert.Equal("InvoiceNumber", change.FieldName);
            Assert.Equal("700", change.Before.FieldValue);
            Assert.Equal("787.50", change.After.FieldValue);
            Assert.Equal("NeedsReview", change.Before.ValidationStatus);
            Assert.Equal("Modified", change.After.ValidationStatus);
            Assert.Equal("787.50", e.AdditionalMetadata["afterValue"]);
            Assert.Equal(field.Id.ToString(), e.AdditionalMetadata["fieldId"]);
        }

        Assert.Empty(history.Single(h => h.EventType == nameof(ReviewDraftSaved)).FieldChanges);
    }

    [Fact]
    public async Task History_Export_Records_ExportGenerated_In_The_Document_History()
    {
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var doc = new DocumentContext { Id = Guid.NewGuid(), TenantId = DefaultTenant.Id };
        await docs.UpsertAsync(doc);

        await new RecordExportGeneratedCommandHandler(docs).Handle(
            new RecordExportGeneratedCommand(doc.Id, DefaultTenant.Id, ExportAuditRecorder.DocumentHistoryExport, "CSV", "reviewer-1"), default);

        var entry = Assert.Single((await docs.GetByIdAsync(doc.Id))!.AuditTrail, a => a.Action == HistoryEventTypes.ExportGenerated);
        Assert.Equal("DocumentHistory", entry.Metadata["exportType"]);
        Assert.Equal("csv", entry.Metadata["format"]);
        Assert.Equal("reviewer-1", entry.Metadata["generatedBy"]);
        Assert.Equal(doc.Id.ToString(), entry.Metadata["documentId"]);
        Assert.True(entry.Metadata.ContainsKey("generatedAt"));
        Assert.True(HistoryEventTypes.Catalogue.ContainsKey(entry.Action));
    }

    [Fact]
    public async Task Review_Audit_Export_Records_ExportGenerated_And_Leaves_The_File_Unchanged()
    {
        var tenant = Guid.NewGuid();
        var reviews = new InMemoryReviewRepository();
        var audit = new InMemoryReviewAuditRepository();
        var docs = new BoldIdp.Infrastructure.InMemoryDocumentRepository();
        var review = Review.Create(tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { Field("A", "v", 0.4m, FieldValidationStatus.NeedsReview) }, DateTime.UtcNow);
        await reviews.SaveAsync(review);
        await docs.UpsertAsync(new DocumentContext { Id = review.DocumentId, TenantId = tenant });
        await audit.StoreAuditAsync(TestIntegrity.Service.Sign(new ReviewAudit(Guid.NewGuid(), review.Id, tenant, "ReviewCreated", null, DateTime.UtcNow, new Dictionary<string, string>())));

        ExportReviewAuditQueryHandler Handler(bool withDocuments) => new(
            new ReviewTenantGuard(reviews, new PlaceholderReviewerRoleLookup()), audit, TestIntegrity.Service,
            new AuditRetentionPolicy(Options.Create(new AuditRetentionOptions())), withDocuments ? docs : null);

        var withRecording = await Handler(true).Handle(new ExportReviewAuditQuery(tenant, review.Id, "csv"), default);
        var without = await Handler(false).Handle(new ExportReviewAuditQuery(tenant, review.Id, "csv"), default);

        Assert.Equal("text/csv", withRecording.ContentType);
        Assert.Equal(without.Content, withRecording.Content);
        Assert.Equal(without.FileName, withRecording.FileName);
        var entry = Assert.Single((await docs.GetByIdAsync(review.DocumentId))!.AuditTrail, a => a.Action == HistoryEventTypes.ExportGenerated);
        Assert.Equal("ReviewAudit", entry.Metadata["exportType"]);
        Assert.Equal("csv", entry.Metadata["format"]);
    }

    private static ReviewAudit Signed(Review review, string type, Guid? fieldId, string? name, string? before, string? after)
    {
        var meta = new Dictionary<string, string>();
        if (fieldId is not null)
        {
            meta["fieldId"] = fieldId.ToString()!;
            meta["fieldName"] = name!;
            meta["beforeValue"] = before!;
            meta["afterValue"] = after!;
            meta["beforeStatus"] = "NeedsReview";
            meta["afterStatus"] = "Modified";
        }

        return TestIntegrity.Service.Sign(new ReviewAudit(Guid.NewGuid(), review.Id, review.TenantId, type, UserA, DateTime.UtcNow, meta) { FieldId = fieldId });
    }
}
