using BoldIdp.Application.Documents;
using BoldIdp.Domain;
using BoldIdp.Infrastructure;
using Xunit;

namespace BoldIdp.UnitTests;

/// <summary>Rejected is a real repository status: the legacy reject handler sets it and the dashboard counts it.</summary>
public sealed class RejectedStatusTests
{
    private static DocumentContext Doc(DocumentStatus status) => new()
    {
        Id = Guid.NewGuid(),
        Status = status,
        DocumentType = "Invoice",
        ClassificationConfidence = 0.9m,
        SchemaName = "Invoice Processing",
        SchemaVersion = "1.0"
    };

    [Fact]
    public async Task Legacy_Reject_Moves_ReviewRequired_Document_To_Rejected()
    {
        var repo = new InMemoryDocumentRepository();
        var doc = Doc(DocumentStatus.ReviewRequired);
        await repo.UpsertAsync(doc);

        var result = await new RejectDocumentReviewCommandHandler(repo)
            .Handle(new RejectDocumentReviewCommand(doc.Id, "Incorrect Extraction", "Claim number incorrect."), CancellationToken.None);

        Assert.True(result.Found);
        Assert.Equal(DocumentStatus.Rejected, (await repo.GetByIdAsync(doc.Id))!.Status);
        Assert.Equal("Incorrect Extraction", (await repo.GetByIdAsync(doc.Id))!.RejectionReason);
    }

    [Fact]
    public async Task Dashboard_Summary_Exposes_Rejected_Count_And_Buckets_Still_Partition()
    {
        var repo = new InMemoryDocumentRepository();
        foreach (var s in new[] { DocumentStatus.Rejected, DocumentStatus.Rejected, DocumentStatus.Completed, DocumentStatus.ReviewRequired, DocumentStatus.Failed })
            await repo.UpsertAsync(Doc(s));

        var response = await new GetDocumentDashboardSummaryQueryHandler(repo)
            .Handle(new GetDocumentDashboardSummaryQuery(), CancellationToken.None);

        Assert.Equal(2, response.Data!.Rejected);
        Assert.Equal(1, response.Data.Completed);
        Assert.Equal(1, response.Data.ReviewRequired);
        Assert.Equal(1, response.Data.Failed);
        Assert.Equal(5, response.Data.Total);
    }

    [Fact]
    public void Rejected_Document_Can_Be_Sent_Back_To_Processing_Only()
    {
        var doc = Doc(DocumentStatus.Rejected);
        Assert.True(doc.CanTransitionTo(DocumentStatus.Processing));
        Assert.False(doc.CanTransitionTo(DocumentStatus.Completed));
        Assert.False(doc.CanTransitionTo(DocumentStatus.ReviewRequired));
    }
}
