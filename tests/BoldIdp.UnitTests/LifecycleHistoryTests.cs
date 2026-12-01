using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class LifecycleHistoryTests
{
    private static DocumentContext Doc(DocumentStatus status) => new()
    {
        Status = status,
        DocumentType = "Invoice",
        ClassificationConfidence = 0.9m,
        SchemaName = "Invoice Processing",
        SchemaVersion = "1.0"
    };

    [Theory]
    [InlineData(DocumentStatus.Uploaded, DocumentStatus.Processing)]
    [InlineData(DocumentStatus.Processing, DocumentStatus.Ready)]
    [InlineData(DocumentStatus.Processing, DocumentStatus.ReviewRequired)]
    [InlineData(DocumentStatus.Processing, DocumentStatus.Failed)]
    [InlineData(DocumentStatus.Ready, DocumentStatus.Completed)]
    [InlineData(DocumentStatus.ReviewRequired, DocumentStatus.Completed)]
    [InlineData(DocumentStatus.Failed, DocumentStatus.Processing)]
    public void Each_Transition_Emits_Exactly_One_Entry_With_From_And_To(DocumentStatus from, DocumentStatus to)
    {
        var doc = Doc(from);
        doc.TransitionTo(to);
        var entry = Assert.Single(doc.AuditTrail);
        Assert.Equal(HistoryEventTypes.DocumentStatusChanged, entry.Action);
        Assert.Equal(from.ToString(), entry.Metadata["from"]);
        Assert.Equal(to.ToString(), entry.Metadata["to"]);
    }

    [Fact]
    public void Archived_Emits_DocumentArchived_Once_With_Standard_Metadata()
    {
        var doc = Doc(DocumentStatus.Completed);
        doc.TransitionTo(DocumentStatus.Archived);
        var entry = Assert.Single(doc.AuditTrail);
        Assert.Equal(HistoryEventTypes.DocumentArchived, entry.Action);
        Assert.Equal("Completed", entry.Metadata["from"]);
        Assert.Equal("Archived", entry.Metadata["to"]);
    }

    [Fact]
    public void Rejected_Transition_Emits_No_Status_Entry()
    {
        var doc = Doc(DocumentStatus.Uploaded);
        Assert.Throws<DocumentLifecycleException>(() => doc.TransitionTo(DocumentStatus.Completed));
        Assert.Empty(doc.AuditTrail);
    }

    [Theory]
    [InlineData(HistoryEventTypes.ClassificationCompleted)]
    [InlineData(HistoryEventTypes.SchemaAssigned)]
    [InlineData(HistoryEventTypes.DocumentArchived)]
    [InlineData(HistoryEventTypes.DocumentStatusChanged)]
    public void New_And_Updated_Events_Are_Workflow_Category(string eventType)
    {
        Assert.Equal(HistoryCategories.Workflow, HistoryEventTypes.Catalogue[eventType].Category);
    }

    [Fact]
    public void Package_History_Event_Names_Stay_Unimplemented()
    {
        foreach (var name in new[] { "SchemaPackageCreated", "SchemaPackageImported", "SchemaPackageExported", "ClassifierUpdated", "DocumentationUpdated" })
        {
            Assert.Null(typeof(HistoryEventTypes).GetField(name));
        }
    }
}
