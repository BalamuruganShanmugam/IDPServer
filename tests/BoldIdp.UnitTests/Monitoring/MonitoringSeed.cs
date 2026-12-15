using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.UnitTests.Monitoring;

/// <summary>Builds documents, reviews and processing jobs with fixed times for the Monitor and Analytics tests.</summary>
public sealed class MonitoringSeed
{
    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("22222222-aaaa-bbbb-cccc-222222222222");
    public static readonly Guid Reviewer = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");

    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IReviewRepository _reviews;
    private readonly IProcessingJobRepository _jobs;

    public MonitoringSeed(BoldIdp.Domain.IDocumentRepository documents, IReviewRepository reviews, IProcessingJobRepository jobs)
    {
        _documents = documents;
        _reviews = reviews;
        _jobs = jobs;
    }

    public static DocumentContext Document(Guid tenant, DateTimeOffset created, DocumentStatus status, ProcessingStage stage, string? schema = "Invoice Processing", string? source = "bold-idp-web", string name = "doc.pdf") => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant,
        OriginalFileName = name,
        FileName = name,
        DisplayFileName = name,
        ContentType = "application/pdf",
        FileHash = "h",
        StoragePath = "p",
        CreatedBy = "test",
        CreatedAt = created.UtcDateTime,
        UploadedAtUtc = created,
        UploadedAt = created,
        Status = status,
        CurrentStage = stage,
        SchemaName = schema,
        SchemaVersion = schema is null ? null : "1.0",
        DocumentType = schema is null ? null : "Invoice",
        ClassificationConfidence = 0.9m,
        SourceSystem = source
    };

    /// <summary>Stores the document. In-memory and database repositories stamp UpdatedAtUtc with the real clock, so a finished document carries ReviewCompletedAtUtc.</summary>
    public async Task<DocumentContext> AddAsync(DocumentContext document)
    {
        await _documents.UpsertAsync(document);
        return document;
    }

    public Task<DocumentContext> FinishedAsync(Guid tenant, DateTimeOffset created, DateTimeOffset finished, DocumentStatus status = DocumentStatus.Completed, string? schema = "Invoice Processing", bool overridden = false)
    {
        var document = Document(tenant, created, status, status == DocumentStatus.Rejected ? ProcessingStage.Rejected : ProcessingStage.Approved, schema);
        document.ReviewCompletedAtUtc = finished;
        if (overridden) document.ClassificationSource = nameof(ClassificationSource.ManualOverride);
        return AddAsync(document);
    }

    /// <summary>A decided review on <paramref name="document"/>: the given fields, of which <paramref name="corrected"/> are changed on approval.</summary>
    public async Task<Review> ReviewAsync(DocumentContext document, DateTimeOffset started, DateTimeOffset decided, bool approve, string[] fields, params string[] corrected)
    {
        var originals = fields.Select(f => new DocumentExtractionField
        {
            Id = Guid.NewGuid(),
            FieldName = f,
            FieldValue = "v-" + f,
            Confidence = 0.95m,
            PageNumber = 1,
            Source = "S",
            ValidationStatus = "Validated"
        }).ToArray();
        var review = Review.Create(document.TenantId, document.Id, Guid.NewGuid(), document.DisplayFileName, "Invoice", document.SchemaName, "1.0",
            new[] { ReviewReason.ManualReviewRequired }, originals, started.UtcDateTime);
        review.AcquireLock(Reviewer, TimeSpan.FromHours(2), started.UtcDateTime);
        if (approve)
        {
            var changes = originals.Where(f => corrected.Contains(f.FieldName)).Select(f => new FieldChange(f.Id, "fixed", Action: ReviewFieldAction.Correct));
            review.Approve(Reviewer, changes, null, Array.Empty<string>(), decided.UtcDateTime);
        }
        else
        {
            review.Reject(Reviewer, "bad scan", false, "n", decided.UtcDateTime);
        }

        review.ClearDomainEvents();
        await _reviews.SaveAsync(review);
        return review;
    }

    public async Task JobAsync(DocumentContext document, DateTimeOffset created, DateTimeOffset? finished, string status = "Completed")
    {
        await _jobs.SaveAsync(new DocumentProcessingJob
        {
            JobId = Guid.NewGuid(),
            DocumentId = document.Id,
            Status = finished is null ? "Processing" : status,
            CurrentStage = finished is null ? "OCRProcessing" : "Completed",
            CreatedAtUtc = created,
            UpdatedAtUtc = finished ?? created
        });
    }
}
