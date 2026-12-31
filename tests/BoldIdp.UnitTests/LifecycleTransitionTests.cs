using BoldIdp.Application.Documents;
using BoldIdp.Application.MappingProfiles;
using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class LifecycleTransitionTests
{
    private static readonly DocumentStatus[] All = Enum.GetValues<DocumentStatus>();

    private static readonly HashSet<(DocumentStatus, DocumentStatus)> Allowed = new()
    {
        (DocumentStatus.Uploaded, DocumentStatus.Processing), (DocumentStatus.Uploaded, DocumentStatus.Failed),
        (DocumentStatus.Processing, DocumentStatus.Ready), (DocumentStatus.Processing, DocumentStatus.ReviewRequired), (DocumentStatus.Processing, DocumentStatus.Failed),
        (DocumentStatus.Ready, DocumentStatus.Completed), (DocumentStatus.Ready, DocumentStatus.Failed),
        (DocumentStatus.ReviewRequired, DocumentStatus.Completed), (DocumentStatus.ReviewRequired, DocumentStatus.Processing), (DocumentStatus.ReviewRequired, DocumentStatus.Failed),
        (DocumentStatus.ReviewRequired, DocumentStatus.Rejected), (DocumentStatus.Rejected, DocumentStatus.Processing),
        (DocumentStatus.Completed, DocumentStatus.Archived),
        (DocumentStatus.Failed, DocumentStatus.Processing)
    };

    private static DocumentContext Ready(DocumentStatus status, bool metadata = true)
    {
        var d = new DocumentContext { Status = status };
        if (metadata)
        {
            d.DocumentType = "Invoice";
            d.ClassificationConfidence = 0.9m;
            d.SchemaName = "Invoice Processing";
            d.SchemaVersion = "1.0";
        }

        return d;
    }

    public static IEnumerable<object[]> Matrix() =>
        from f in All from t in All select new object[] { f, t };

    [Fact]
    public void Archived_Is_Six_Rejected_Is_Seven_And_Existing_Values_Are_Unchanged()
    {
        Assert.Equal(8, All.Length);
        Assert.Equal(7, (int)DocumentStatus.Rejected);
        Assert.Equal(6, (int)DocumentStatus.Archived);
        Assert.Equal(5, (int)DocumentStatus.Ready);
        Assert.Equal(0, (int)DocumentStatus.Uploaded);
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Full_8x8_Matrix_Matches_Spec_Table(DocumentStatus from, DocumentStatus to)
    {
        var doc = Ready(from);
        if (Allowed.Contains((from, to)))
        {
            Assert.True(doc.CanTransitionTo(to));
            doc.TransitionTo(to);
            Assert.Equal(to, doc.Status);
        }
        else
        {
            Assert.False(doc.CanTransitionTo(to));
            var ex = Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(to));
            Assert.False(ex.MetadataNotReady);
            Assert.Equal(from, doc.Status);
        }
    }

    [Theory]
    [InlineData(DocumentStatus.Ready)]
    [InlineData(DocumentStatus.ReviewRequired)]
    [InlineData(DocumentStatus.Completed)]
    public void Metadata_Guard_Blocks_Visible_States_For_Each_Missing_Field(DocumentStatus target)
    {
        foreach (var field in new[] { "DocumentType", "ClassificationConfidence", "SchemaName", "SchemaVersion" })
        {
            var from = target == DocumentStatus.Completed ? DocumentStatus.Ready : DocumentStatus.Processing;
            var doc = Ready(from);
            switch (field)
            {
                case "DocumentType": doc.DocumentType = " "; break;
                case "ClassificationConfidence": doc.ClassificationConfidence = null; break;
                case "SchemaName": doc.SchemaName = null; break;
                case "SchemaVersion": doc.SchemaVersion = string.Empty; break;
            }

            var ex = Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(target));
            Assert.True(ex.MetadataNotReady);
            Assert.Contains(field, ex.Message);
            Assert.Equal(from, doc.Status);
        }
    }

    [Fact]
    public void Out_Of_Range_Confidence_Is_Invalid()
    {
        var doc = Ready(DocumentStatus.Processing);
        doc.ClassificationConfidence = 1.5m;
        Assert.True(Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(DocumentStatus.Ready)).MetadataNotReady);
    }

    [Theory]
    [InlineData(DocumentStatus.Processing, DocumentStatus.Ready)]
    [InlineData(DocumentStatus.Processing, DocumentStatus.ReviewRequired)]
    [InlineData(DocumentStatus.Ready, DocumentStatus.Completed)]
    public void Complete_Metadata_Allows_Ready_ReviewRequired_And_Completed(DocumentStatus from, DocumentStatus to)
    {
        var doc = Ready(from);
        doc.TransitionTo(to);
        Assert.Equal(to, doc.Status);
    }

    [Fact]
    public void Non_Visible_States_Do_Not_Need_Metadata()
    {
        var doc = Ready(DocumentStatus.Uploaded, metadata: false);
        doc.TransitionTo(DocumentStatus.Processing);
        doc.TransitionTo(DocumentStatus.Failed);
        doc.TransitionTo(DocumentStatus.Processing);
        Assert.Equal(DocumentStatus.Processing, doc.Status);
    }

    [Fact]
    public void Archived_Is_Terminal_And_ReadOnly()
    {
        var doc = Ready(DocumentStatus.Archived);
        foreach (var s in All) Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(s));
        Assert.Throws<DocumentLifecycleException>(() => doc.EnsureNotArchived());
    }

    [Fact]
    public async Task Archived_Rejects_Override_And_Review_Commands()
    {
        var doc = Ready(DocumentStatus.Archived);
        doc.CurrentStage = ProcessingStage.ExtractionCompleted;
        var repo = new Repo(doc);
        var resolver = new BoldIdp.Application.Processing.DocumentSchemaResolver(new BoldIdp.Application.Processing.StaticSchemaMatchEngine(new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary()));

        await Assert.ThrowsAsync<DocumentLifecycleException>(() =>
            new OverrideDocumentClassificationCommandHandler(repo, resolver).Handle(new OverrideDocumentClassificationCommand(doc.Id, "Passport", "x", doc.TenantId), default));
        await Assert.ThrowsAsync<DocumentLifecycleException>(() =>
            new ApproveDocumentReviewCommandHandler(repo).Handle(new ApproveDocumentReviewCommand(doc.Id, "r", null, doc.TenantId), default));
        await Assert.ThrowsAsync<DocumentLifecycleException>(() =>
            new RejectDocumentReviewCommandHandler(repo).Handle(new RejectDocumentReviewCommand(doc.Id, "r", "why", null, doc.TenantId), default));
        await Assert.ThrowsAsync<DocumentLifecycleException>(() =>
            new GetDocumentOcrQueryHandler(repo).Handle(new GetDocumentOcrQuery(doc.Id, doc.TenantId), default));
        Assert.Equal(DocumentStatus.Archived, doc.Status);
    }

    [Theory]
    [InlineData(DocumentStatus.ReviewRequired)]
    [InlineData(DocumentStatus.Rejected)]
    [InlineData(DocumentStatus.Failed)]
    public async Task Reading_The_Ocr_Text_Never_Changes_The_Document(DocumentStatus status)
    {
        var doc = Ready(status);
        doc.CurrentStage = ProcessingStage.ExtractionCompleted;
        var handler = new GetDocumentOcrQueryHandler(new Repo(doc));
        var history = doc.AuditTrail.Count;

        Assert.False((await handler.Handle(new GetDocumentOcrQuery(doc.Id, doc.TenantId), default)).Succeeded);
        doc.OcrResult = new OcrResult(doc.Id, "Test", "Total 10.00", 0.9m);
        var read = await handler.Handle(new GetDocumentOcrQuery(doc.Id, doc.TenantId), default);

        Assert.Equal("Total 10.00", read.Data!.RawText);
        Assert.Equal((status, ProcessingStage.ExtractionCompleted, history), (doc.Status, doc.CurrentStage, doc.AuditTrail.Count));
    }

    [Fact]
    public async Task Review_Status_And_Stage_Changes_Never_Modify_Document_Status()
    {
        var doc = Ready(DocumentStatus.Ready);
        doc.ReviewAssignment = new DocumentReviewAssignment { DocumentId = doc.Id, ReviewStatus = ReviewStatus.Pending };
        foreach (var s in Enum.GetValues<ReviewStatus>())
        {
            doc.ReviewAssignment.ReviewStatus = s;
            Assert.Equal(DocumentStatus.Ready, doc.Status);
        }

        doc.CurrentStage = ProcessingStage.InReview;
        Assert.Equal(DocumentStatus.Ready, doc.Status);
        Assert.Equal("Ready", DocumentMappingProfile.ToRepositoryDto(doc).BusinessStatus);

        // Opening the review workspace (stage -> InReview) leaves the lifecycle where it was.
        var repo = new Repo(doc);
        await new GetDocumentReviewQueryHandler(repo).Handle(new GetDocumentReviewQuery(doc.Id, "v", doc.TenantId), default);
        Assert.Equal(ProcessingStage.InReview, doc.CurrentStage);
        Assert.Equal(DocumentStatus.Ready, doc.Status);
    }

    [Fact]
    public void Archived_Appears_In_Filter_Labels_And_Business_Status()
    {
        var doc = Ready(DocumentStatus.Archived);
        Assert.True(DocumentInboxSearch_Matches(doc, "Archived"));
        Assert.False(DocumentInboxSearch_Matches(doc, "completed"));
        Assert.Equal("Archived", DocumentMappingProfile.ToRepositoryDto(doc).BusinessStatus);
    }

    [Fact]
    public async Task Kpi_Counts_Agree_With_Grid_Filters_Including_Archived()
    {
        var docs = new[]
        {
            Ready(DocumentStatus.Uploaded), Ready(DocumentStatus.Processing), Ready(DocumentStatus.Ready), Ready(DocumentStatus.ReviewRequired),
            Ready(DocumentStatus.Completed), Ready(DocumentStatus.Failed), Ready(DocumentStatus.Archived), Ready(DocumentStatus.Archived)
        };
        var repo = new Repo(docs);
        var kpi = (await new GetDocumentDashboardSummaryQueryHandler(repo).Handle(new GetDocumentDashboardSummaryQuery(null), default)).Data!;

        Assert.Equal(2, kpi.Archived);
        Assert.Equal(docs.Length, kpi.Processing + kpi.NeedsReview + kpi.Ready + kpi.Completed + kpi.Failed + kpi.Archived);
        Assert.Equal(kpi.Archived, docs.Count(d => DocumentInboxSearch_Matches(d, "archived")));
        Assert.Equal(kpi.Completed, docs.Count(d => DocumentInboxSearch_Matches(d, "completed")));
        Assert.Equal(kpi.Processing, docs.Count(d => DocumentInboxSearch_Matches(d, "processing")));
        Assert.Equal(kpi.Failed, docs.Count(d => DocumentInboxSearch_Matches(d, "failed")));
        Assert.Equal(kpi.Ready, docs.Count(d => DocumentInboxSearch_Matches(d, "ready")));
        Assert.Equal(kpi.NeedsReview, docs.Count(d => DocumentInboxSearch_Matches(d, "needsreview")));
    }

    private static bool DocumentInboxSearch_Matches(DocumentContext d, string status)
    {
        var t = typeof(BoldIdp.Application.AssemblyReference).Assembly.GetTypes().Single(x => x.Name == "DocumentInboxSearch");
        return (bool)t.GetMethod("MatchesStatus")!.Invoke(null, new object?[] { d, status })!;
    }

    private sealed class Repo : IDocumentRepository
    {
        private readonly Dictionary<Guid, DocumentContext> _d;
        public Repo(params DocumentContext[] docs) => _d = docs.ToDictionary(x => x.Id);
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) { _d.TryGetValue(id, out var x); return Task.FromResult(x); }
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<DocumentContext>>(_d.Values.ToArray());
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) { _d[document.Id] = document; return Task.CompletedTask; }
    }
}
