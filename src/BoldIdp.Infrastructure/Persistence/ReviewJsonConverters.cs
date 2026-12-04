using System.Text.Json;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BoldIdp.Infrastructure.Persistence;

/// <summary>The saved draft of a review (changes by field plus notes) as one JSON column. The class builds itself from its constructor, so it is written out by hand.</summary>
internal sealed class ReviewDraftConverter : ValueConverter<ReviewDraftData, string>
{
    private sealed record Stored(Dictionary<Guid, FieldChange>? Changes, string? Notes, List<DocumentExtractionField>? Added = null, List<Guid>? Deleted = null, Dictionary<Guid, string>? Renames = null);

    public ReviewDraftConverter() : base(draft => ToJson(draft), json => FromJson(json))
    {
    }

    internal static string ToJson(ReviewDraftData draft) =>
        JsonSerializer.Serialize(new Stored(draft.Changes.ToDictionary(x => x.Key, x => x.Value), draft.Notes, draft.Added.ToList(), draft.Deleted.ToList(), draft.Renames.ToDictionary(x => x.Key, x => x.Value)), JsonColumn.Serializer.Options);

    internal static ReviewDraftData FromJson(string json)
    {
        var stored = JsonSerializer.Deserialize<Stored>(json, JsonColumn.Serializer.Options) ?? new Stored(null, null);
        return new ReviewDraftData(stored.Changes ?? new Dictionary<Guid, FieldChange>(), stored.Notes, stored.Added, stored.Deleted, stored.Renames);
    }
}

internal sealed class ReviewDraftComparer : ValueComparer<ReviewDraftData>
{
    public ReviewDraftComparer() : base(
        (a, b) => (a == null && b == null) || (a != null && b != null && ReviewDraftConverter.ToJson(a) == ReviewDraftConverter.ToJson(b)),
        value => value == null ? 0 : ReviewDraftConverter.ToJson(value).GetHashCode(),
        value => value == null ? null! : ReviewDraftConverter.FromJson(ReviewDraftConverter.ToJson(value)))
    {
    }
}

/// <summary>The approved data of a review (the final fields plus notes) as one JSON column.</summary>
internal sealed class ReviewApprovedConverter : ValueConverter<ReviewApprovedData, string>
{
    private sealed record Stored(List<DocumentExtractionField>? Fields, string? Notes);

    public ReviewApprovedConverter() : base(data => ToJson(data), json => FromJson(json))
    {
    }

    internal static string ToJson(ReviewApprovedData data) =>
        JsonSerializer.Serialize(new Stored(data.Fields.ToList(), data.Notes), JsonColumn.Serializer.Options);

    internal static ReviewApprovedData FromJson(string json)
    {
        var stored = JsonSerializer.Deserialize<Stored>(json, JsonColumn.Serializer.Options) ?? new Stored(null, null);
        return new ReviewApprovedData(stored.Fields ?? new List<DocumentExtractionField>(), stored.Notes);
    }
}

internal sealed class ReviewApprovedComparer : ValueComparer<ReviewApprovedData>
{
    public ReviewApprovedComparer() : base(
        (a, b) => (a == null && b == null) || (a != null && b != null && ReviewApprovedConverter.ToJson(a) == ReviewApprovedConverter.ToJson(b)),
        value => value == null ? 0 : ReviewApprovedConverter.ToJson(value).GetHashCode(),
        value => value == null ? null! : ReviewApprovedConverter.FromJson(ReviewApprovedConverter.ToJson(value)))
    {
    }
}
