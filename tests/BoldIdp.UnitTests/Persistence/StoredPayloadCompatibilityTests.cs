using BoldIdp.Domain;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Processing;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Persistence;
using Xunit;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>
/// Release guard. The files under Fixtures/Persistence are payloads exactly as release 1 wrote them to the database. Every later build
/// must still read them. If this fails, a change to a stored class would break rows that customers already have: add the new field
/// as optional instead of renaming or removing the old one, or teach the reader about the old name.
/// </summary>
public sealed class StoredPayloadCompatibilityTests
{
    private readonly PersistenceSerializer _serializer = new();

    private static string Load(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Persistence", name)).Trim();

    [Fact]
    public void Review_Written_By_Release_1_Is_Still_Readable()
    {
        var review = (Review)_serializer.Deserialize(Load("review-legacy-v1.json"), typeof(Review));

        Assert.NotEqual(Guid.Empty, review.Id);
        Assert.NotEqual(Guid.Empty, review.ExtractionId);
        Assert.Equal(BoldIdp.Domain.Reviews.ReviewStatus.Approved, review.ReviewStatus);
        Assert.False(string.IsNullOrEmpty(review.DocumentName));
        Assert.NotNull(review.ApprovedData);
        Assert.NotEmpty(review.OriginalFields);
    }

    [Fact]
    public void DocumentContext_Written_By_Release_1_Is_Still_Readable()
    {
        var document = (DocumentContext)_serializer.Deserialize(Load("document-context-legacy-v1.json"), typeof(DocumentContext));
        Assert.NotEqual(Guid.Empty, document.Id);
        Assert.False(string.IsNullOrEmpty(document.FileName));
    }

    [Fact]
    public void Review_Round_Trip_Keeps_Everything_The_Queue_And_Workflow_Depend_On()
    {
        var original = (Review)_serializer.Deserialize(Load("review-legacy-v1.json"), typeof(Review));
        var again = (Review)_serializer.Deserialize(_serializer.Serialize(original), typeof(Review));

        Assert.Equal(original.Id, again.Id);
        Assert.Equal(original.TenantId, again.TenantId);
        Assert.Equal(original.DocumentId, again.DocumentId);
        Assert.Equal(original.ExtractionId, again.ExtractionId);
        Assert.Equal(original.ReviewStatus, again.ReviewStatus);
        Assert.Equal(original.ReviewReason, again.ReviewReason);
        Assert.Equal(original.IssueCount, again.IssueCount);
        Assert.Equal(original.OverallConfidence, again.OverallConfidence);
        Assert.Equal(original.AssignedTo, again.AssignedTo);
        Assert.Equal(original.CreatedAt, again.CreatedAt);
        Assert.Equal(original.UpdatedAt, again.UpdatedAt);
        Assert.Equal(original.RowVersion, again.RowVersion);
        Assert.Equal(original.Reasons, again.Reasons);
        Assert.Equal(original.OriginalFields.Count, again.OriginalFields.Count);
    }

    // ---- Stored-name contract ---------------------------------------------------------------------------------------------------
    // Reviews, export jobs, delivery records and review events are stored field by field. The names below are what is written to
    // customers' databases. A name may be ADDED. A name must never disappear or change: old rows would silently lose that value.
    // If you rename a member on purpose, keep the old stored name working with an alias in PersistenceSerializer, then add the new
    // name here. Never edit or delete a line to make this test pass without that.

    private static readonly string StoredNamesFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Persistence", "stored-names.txt");

    private IEnumerable<string> CurrentNames()
    {
        foreach (var type in new[] { typeof(Review) })
        {
            foreach (var name in _serializer.ReadableNames(type)) yield return $"{type.Name}:{name}";
        }

        foreach (var type in BoldIdp.Infrastructure.Persistence.ReviewEventSerializer.EventTypes.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            foreach (var name in BoldIdp.Infrastructure.Persistence.ReviewEventSerializer.StoredNames(type)) yield return $"{type.Name}:{name}";
        }
    }

    [Fact]
    public void Every_Stored_Name_Ever_Released_Is_Still_Readable()
    {
        var released = File.ReadAllLines(StoredNamesFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        var current = CurrentNames().ToHashSet(StringComparer.Ordinal);

        var lost = released.Where(name => !current.Contains(name)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.True(lost.Length == 0,
            "These stored names are no longer read, so rows already in customers' databases would lose them: " + string.Join(", ", lost) +
            ". Keep the old name working (alias in PersistenceSerializer) instead of renaming it.");
    }

    [Fact]
    public void New_Stored_Names_Are_Recorded_In_The_Contract_File()
    {
        var released = File.ReadAllLines(StoredNamesFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        var added = CurrentNames().Where(name => !released.Contains(name)).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.True(added.Length == 0,
            "New stored names must be added to Fixtures/Persistence/stored-names.txt so the next release guards them: " + string.Join(", ", added));
    }
}
