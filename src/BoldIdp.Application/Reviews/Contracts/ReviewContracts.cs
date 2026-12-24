using System.Text.Json.Serialization;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Contracts;

/// <summary>Shared review contracts (S-004R §2.11). Enums serialize by name; bodies reject unknown properties.</summary>
public sealed record ValidationErrorDto(string Field, string Message, string Code);

/// <summary>
/// The one description of why a field blocks approval (IDP-RV-003). The workspace <c>approval</c> block, the draft response and the
/// approve 422 all take their reason, requiredness and wording from here, so the three can never describe the same blocker differently.
/// </summary>
public static class ApprovalBlocker
{
    public const string NoValue = "NoValue";
    public const string NeedsReview = "NeedsReview";

    public static string Reason(BoldIdp.Domain.Reviews.UnresolvedRequiredField blocker) => blocker.HasValue ? NeedsReview : NoValue;

    public static string Message(BoldIdp.Domain.Reviews.UnresolvedRequiredField blocker) => (blocker.Required, blocker.HasValue) switch
    {
        (true, true) => "Required field still needs review.",
        (true, false) => "Required field has no value.",
        (false, _) => "Field still needs review before the review can be approved."
    };
}

public sealed record ReviewSummaryDto(
    int TotalFields,
    int ValidatedFields,
    int NeedsReviewFields,
    int MissingFields,
    int ModifiedFields,
    int IssueCount,
    decimal OverallConfidence,
    int LowConfidenceFields = 0)
{
    /// <summary>Confidence is 0-1 inside the domain and 0-100 on the API (D3); this is the one place it is converted.</summary>
    public static ReviewSummaryDto From(ReviewSummary s) => new(
        s.TotalFields, s.ValidatedFields, s.NeedsReviewFields, s.MissingFields, s.ModifiedFields, s.IssueCount,
        ConfidenceScale.ToPercent(s.OverallConfidence), s.LowConfidenceFields);
}

public static class ConfidenceScale
{
    public static decimal ToPercent(decimal confidence) => Math.Round(Math.Clamp(confidence, 0m, 1m) * 100m, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Reviewer edit of one field. <see cref="LocationMetadata"/> is the single bounding-region representation (§1.2).
/// Contract (IDP-RV-001, IDP-RV-004): the accepted properties are exactly <c>fieldId</c>, <c>fieldValue</c>, <c>locationMetadata</c> and <c>action</c>;
/// any other property, including <c>reviewAction</c>, is rejected with 400 InvalidValue. <c>action</c> is <c>Validate</c> (confirm the current value,
/// <c>fieldValue</c> may be omitted) or <c>Correct</c> (supply a new value). <c>fieldValue</c> is required for every change except Validate;
/// a missing value is rejected and never treated as empty, so a field is cleared only by sending an empty string.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModifiedFieldDto(Guid FieldId, string? FieldValue, LocationMetadata? LocationMetadata = null, ReviewFieldAction? Action = null);

/// <summary>IDP-RV-005: a region with every value at its default (an empty object) means "no region", not an invalid one.</summary>
public static class LocationMetadataRules
{
    public static bool IsEmpty(LocationMetadata? location) =>
        location is null
        || (location.PageNumber == 0 && location.X == 0 && location.Y == 0 && location.Width == 0 && location.Height == 0
            && location.PageWidth is null && location.PageHeight is null);

    /// <summary>The region to validate and store: null when none was really provided.</summary>
    public static LocationMetadata? OrNull(LocationMetadata? location) => IsEmpty(location) ? null : location;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewLockRequest(Guid? CorrelationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveReviewDraftRequest(
    IReadOnlyList<ModifiedFieldDto>? ModifiedFields,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null,
    IReadOnlyList<RowOperationDto>? RowOperations = null,
    Guid? SessionId = null,
    long? LockGeneration = null);

/// <summary>Add a row to, or delete a row from, a table of the review's schema. <c>Operation</c> is "Add" or "Delete"; <c>RowIndex</c> (1-based) is only for Delete.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RowOperationDto(string Operation, string TablePath, int? RowIndex = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApproveReviewRequest(
    IReadOnlyList<ModifiedFieldDto>? ModifiedFields,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null,
    string? OverrideReason = null,
    Guid? SessionId = null,
    long? LockGeneration = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RejectReviewRequest(
    string? Reason,
    string? Notes,
    string? RowVersion,
    Guid? CorrelationId = null,
    Guid? SessionId = null,
    long? LockGeneration = null);

/// <summary>Picks the schema of the reviewed document (ST-SCHSEL).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChooseReviewSchemaRequest(string? SchemaName, string? RowVersion, Guid? CorrelationId = null, Guid? SessionId = null, long? LockGeneration = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssignReviewRequest(Guid ReviewerId, string? Notes, string? RowVersion, Guid? CorrelationId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReassignReviewRequest(Guid ToReviewerId, string? Reason, string? Notes, string? RowVersion, Guid? CorrelationId = null);

/// <summary>Paging/search parameters shared by list endpoints (S-004R §2.1, §2.11).</summary>
public sealed record ReviewPagingParameters(int Page = 1, int PageSize = 10, string? Search = null);

/// <summary><c>rowVersion</c> is an opaque base64 string (S-004R §4.1.1).</summary>
public static class ReviewRowVersion
{
    public static string Encode(byte[] rowVersion) => Convert.ToBase64String(rowVersion);

    public static bool TryDecode(string? value, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        try
        {
            bytes = Convert.FromBase64String(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>Resolves the correlation id of a mutating request: body value, else the ambient request id, else a new one.</summary>
public static class ReviewCorrelation
{
    public static string Resolve(Guid? bodyCorrelationId, string? ambient) =>
        bodyCorrelationId is { } id && id != Guid.Empty ? id.ToString()
        : !string.IsNullOrWhiteSpace(ambient) ? ambient
        : Guid.NewGuid().ToString();
}
