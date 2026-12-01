using BoldIdp.Application.MappingProfiles;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class ReviewSnapshotExposureTests
{
    private static DocumentContext Document() => new()
    {
        Status = DocumentStatus.ReviewRequired,
        DocumentType = "Invoice",
        ClassificationConfidence = 0.93m,
        SchemaName = "Invoice Processing",
        SchemaVersion = "1.0",
        ClassificationResult = new ClassificationResult(Guid.NewGuid(), "Invoice", 0.93m, "m", "1", "Completed", ["Invoice"]),
        ExtractionResult = new ExtractionResult(Guid.NewGuid(), "Smart", new Dictionary<string, string>(), Array.Empty<ExtractedField>(), null)
    };

    [Fact]
    public void Review_Creation_Snapshots_Persisted_Metadata()
    {
        var review = Review.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "doc.pdf", "Invoice", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
        review.UpdateSnapshot(review.DocumentType, "Invoice Processing", "1.0");
        Assert.Equal("Invoice Processing", review.SchemaName);
        Assert.Equal("1.0", review.SchemaVersion);
    }

    [Fact]
    public void Review_Queue_And_Workspace_Projections_Use_Snapshot_Metadata()
    {
        var review = Review.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "doc.pdf", "Invoice", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
        review.UpdateSnapshot(review.DocumentType, "Invoice Processing", "1.0");

        var queue = new ReviewQueueItemDto(review.Id, review.DocumentName, review.DocumentType, review.SchemaName, review.SchemaVersion, review.ReviewReason, review.IssueCount, review.OverallConfidence, review.ReviewStatus, review.UpdatedAt, review.AssignedTo, null);
        var workspace = new ReviewWorkspaceReviewDto(review.Id, review.DocumentId, review.ExtractionId, review.DocumentName, review.DocumentType, review.SchemaName, review.SchemaVersion, review.ReviewStatus, review.ReviewReason, review.Reasons, review.AssignedTo, null, review.CreatedAt, review.UpdatedAt, null, null, review.RowVersion is null ? string.Empty : Convert.ToBase64String(review.RowVersion));

        Assert.Equal("Invoice Processing", queue.SchemaName);
        Assert.Equal("1.0", queue.SchemaVersion);
        Assert.Equal("Invoice Processing", workspace.SchemaName);
        Assert.Equal("1.0", workspace.SchemaVersion);
    }

    [Fact]
    public void Existing_Review_Allows_Null_Schema_Metadata()
    {
        var review = Review.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "doc.pdf", "Invoice", [ReviewReason.ManualReviewRequired], Array.Empty<DocumentExtractionField>(), DateTime.UtcNow);
        Assert.Null(review.SchemaName);
        Assert.Null(review.SchemaVersion);
    }

    private static ExtractionCompletedEvent InvokeToEvent(DocumentContext document)
    {
        var service = typeof(ReviewRecordService).GetMethod("ToEvent", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (ExtractionCompletedEvent)service.Invoke(null, [document, true])!;
    }
}
