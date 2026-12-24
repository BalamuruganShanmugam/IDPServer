using System.Globalization;
using System.Text.Json.Serialization;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Queue;

/// <summary>
/// Queue item (S-004R §2.1): the six core fields plus the identifier; assignee and lock owner are optional. DocumentId lets a client open a document's review without a lookup per candidate. No repository, processing or extracted-value fields.
/// The display names are null when the user store is not available or the user was deleted.
/// </summary>
public sealed record ReviewQueueItemDto(
    Guid ReviewId,
    string DocumentName,
    string DocumentType,
    string? SchemaName,
    string? SchemaVersion,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewReason ReviewReason,
    int IssueCount,
    decimal Confidence,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] ReviewStatus ReviewStatus,
    DateTime UpdatedAt,
    Guid? AssignedTo = null,
    Guid? LockedBy = null,
    string? AssignedToName = null,
    string? LockedByName = null,
    Guid? DocumentId = null);

public sealed record ReviewQueueResponse(IReadOnlyList<ReviewQueueItemDto> Items, int TotalCount, int Page, int PageSize, bool HasMore);

/// <summary>Raw query-string values; parsing and validation errors are reported as 400 by the handler.</summary>
public sealed record GetReviewQueueQuery(
    Guid TenantId,
    Guid? CallerId,
    int Page = 1,
    int PageSize = 10,
    IReadOnlyList<string>? Status = null,
    IReadOnlyList<string>? Reason = null,
    string? AssignedTo = null,
    string? Search = null,
    string? UpdatedFrom = null,
    string? UpdatedTo = null,
    string? SortBy = null,
    string? SortDirection = null) : IRequest<ReviewQueueResponse>;

public static class ReviewQueueSort
{
    public const string UpdatedAt = "updatedat";
    public const string IssueCount = "issuecount";
    public const string Confidence = "confidence";
    public const string DocumentName = "documentname";
    public const string Priority = "priority";

    public static readonly string[] Allowed = { "updatedAt", "issueCount", "confidence", "documentName", "priority" };

    /// <summary>Derived priority tier (S-004R §1.4): ClassificationUncertain and MissingRequiredField ahead of the rest.</summary>
    public static int ReasonWeight(ReviewReason reason) =>
        reason is ReviewReason.ClassificationUncertain or ReviewReason.MissingRequiredField ? 0 : 1;
}

/// <summary>Parsing of raw queue parameters; shared by the validator (rejects) and the handler (consumes already-validated values).</summary>
public static class ReviewQueueParameterParser
{
    public static bool TryParseEnum<T>(string? value, out T result) where T : struct, Enum =>
        Enum.TryParse(value, true, out result) && !long.TryParse(value, out _) && Enum.IsDefined(result);

    public static bool IsMe(string? value) => string.Equals(value, "me", StringComparison.OrdinalIgnoreCase);

    public static bool TryParseDate(string? value, out DateTime result) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out result);

    public static List<T> ParseEnums<T>(IReadOnlyList<string>? values) where T : struct, Enum =>
        (values ?? Array.Empty<string>()).Where(v => TryParseEnum<T>(v, out _)).Select(v => { TryParseEnum<T>(v, out var r); return r; }).ToList();

    public static DateTime? ParseDate(string? value) => !string.IsNullOrWhiteSpace(value) && TryParseDate(value, out var d) ? d : null;
}

/// <summary>Queue request constraints (S-004R §2.1, §2.11). Violations are 400 with per-field errors.</summary>
public sealed class GetReviewQueueQueryValidator : AbstractValidator<GetReviewQueueQuery>
{
    public GetReviewQueueQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).OverridePropertyName("page").WithMessage("page must be at least 1.").WithErrorCode("OutOfRange");
        RuleFor(x => x.PageSize).InclusiveBetween(1, ReviewLimits.MaxPageSize).OverridePropertyName("pageSize")
            .WithMessage($"pageSize must be between 1 and {ReviewLimits.MaxPageSize}.").WithErrorCode("OutOfRange");
        RuleFor(x => x.Search).MaximumLength(ReviewLimits.MaxSearch).OverridePropertyName("search")
            .WithMessage($"search must be at most {ReviewLimits.MaxSearch} characters.").WithErrorCode("TooLong");

        RuleFor(x => x.Status).Must(l => l is null || l.All(v => ReviewQueueParameterParser.TryParseEnum<ReviewStatus>(v, out _)))
            .OverridePropertyName("status").WithMessage("status contains an unknown value.").WithErrorCode("InvalidValue");
        RuleFor(x => x.Reason).Must(l => l is null || l.All(v => ReviewQueueParameterParser.TryParseEnum<ReviewReason>(v, out _)))
            .OverridePropertyName("reason").WithMessage("reason contains an unknown value.").WithErrorCode("InvalidValue");

        RuleFor(x => x.AssignedTo)
            .Must(v => ReviewQueueParameterParser.IsMe(v) || Guid.TryParse(v, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.AssignedTo))
            .OverridePropertyName("assignedTo").WithMessage("assignedTo must be a guid or 'me'.").WithErrorCode("InvalidValue");

        RuleFor(x => x.UpdatedFrom).Must(v => ReviewQueueParameterParser.TryParseDate(v, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.UpdatedFrom))
            .OverridePropertyName("updatedFrom").WithMessage("updatedFrom must be an ISO 8601 date-time.").WithErrorCode("InvalidValue");
        RuleFor(x => x.UpdatedTo).Must(v => ReviewQueueParameterParser.TryParseDate(v, out _))
            .When(x => !string.IsNullOrWhiteSpace(x.UpdatedTo))
            .OverridePropertyName("updatedTo").WithMessage("updatedTo must be an ISO 8601 date-time.").WithErrorCode("InvalidValue");
        RuleFor(x => x).Must(x => ReviewQueueParameterParser.ParseDate(x.UpdatedFrom) is not { } f
                                  || ReviewQueueParameterParser.ParseDate(x.UpdatedTo) is not { } t || f <= t)
            .OverridePropertyName("updatedFrom").WithMessage("updatedFrom must not be after updatedTo.").WithErrorCode("InvalidRange");

        RuleFor(x => x.SortBy)
            .Must(v => ReviewQueueSort.Allowed.Any(a => a.Equals(v, StringComparison.OrdinalIgnoreCase)))
            .When(x => x.SortBy is not null)
            .OverridePropertyName("sortBy").WithMessage($"sortBy must be one of: {string.Join(", ", ReviewQueueSort.Allowed)}.").WithErrorCode("InvalidValue");
        RuleFor(x => x.SortDirection)
            .Must(v => v is not null && (v.Equals("asc", StringComparison.OrdinalIgnoreCase) || v.Equals("desc", StringComparison.OrdinalIgnoreCase)))
            .When(x => x.SortDirection is not null)
            .OverridePropertyName("sortDirection").WithMessage("sortDirection must be 'asc' or 'desc'.").WithErrorCode("InvalidValue");
    }
}

/// <summary>What a queue page asks for. SortBy is lower-case and null for the default order.</summary>
public sealed record ReviewQueueCriteria(
    IReadOnlyCollection<ReviewStatus> Statuses,
    IReadOnlyCollection<ReviewReason> Reasons,
    Guid? AssignedTo,
    string? Search,
    DateTime? UpdatedFrom,
    DateTime? UpdatedTo,
    string? SortBy,
    bool Descending,
    int Page,
    int PageSize,
    IReadOnlyCollection<string>? SchemaNames = null);

public sealed record ReviewQueuePage(IReadOnlyList<Review> Items, int Total);

/// <summary>Raw numbers behind <see cref="ReviewStatsResponse"/>; durations are in seconds.</summary>
public sealed record ReviewStatsData(
    IReadOnlyDictionary<ReviewStatus, int> ByStatus,
    IReadOnlyDictionary<ReviewReason, int> ByReason,
    IReadOnlyCollection<double> DurationsSeconds,
    DateTime? OldestNeedsReviewAt);

/// <summary>Queue ordering (D-S004R-05-Ordering-001). Used by in-memory stores; the database store mirrors it in SQL.</summary>
public static class ReviewQueueOrdering
{
    public static IEnumerable<Review> Order(IEnumerable<Review> source, string? sortBy, bool descending)
    {
        IOrderedEnumerable<Review> ordered;
        switch (sortBy)
        {
            case null:
                // D-S004R-05-Ordering-001: createdAt, then derived priority (highest first), then reviewId ascending.
                ordered = (descending ? source.OrderByDescending(r => r.CreatedAt) : source.OrderBy(r => r.CreatedAt))
                    .ThenBy(r => ReviewQueueSort.ReasonWeight(r.ReviewReason)).ThenByDescending(r => r.IssueCount);
                break;
            case ReviewQueueSort.Priority:
                // Highest priority first when descending: reason weight, higher issueCount, older createdAt.
                ordered = descending
                    ? source.OrderBy(r => ReviewQueueSort.ReasonWeight(r.ReviewReason)).ThenByDescending(r => r.IssueCount).ThenBy(r => r.CreatedAt)
                    : source.OrderByDescending(r => ReviewQueueSort.ReasonWeight(r.ReviewReason)).ThenBy(r => r.IssueCount).ThenByDescending(r => r.CreatedAt);
                break;
            case ReviewQueueSort.IssueCount:
                ordered = descending ? source.OrderByDescending(r => r.IssueCount) : source.OrderBy(r => r.IssueCount);
                break;
            case ReviewQueueSort.Confidence:
                ordered = descending ? source.OrderByDescending(r => r.OverallConfidence) : source.OrderBy(r => r.OverallConfidence);
                break;
            case ReviewQueueSort.DocumentName:
                ordered = descending
                    ? source.OrderByDescending(r => r.DocumentName, StringComparer.OrdinalIgnoreCase)
                    : source.OrderBy(r => r.DocumentName, StringComparer.OrdinalIgnoreCase);
                break;
            default:
                ordered = descending ? source.OrderByDescending(r => r.UpdatedAt) : source.OrderBy(r => r.UpdatedAt);
                break;
        }

        return ordered.ThenBy(r => r.Id);
    }
}

public sealed class GetReviewQueueQueryHandler : IRequestHandler<GetReviewQueueQuery, ReviewQueueResponse>
{
    private readonly IReviewRepository _reviews;
    private readonly ICallerSchemaScope? _scope;
    private readonly ITenantUserRepository? _users;

    public GetReviewQueueQueryHandler(IReviewRepository reviews, ICallerSchemaScope? scope = null, ITenantUserRepository? users = null)
    {
        _reviews = reviews;
        _scope = scope;
        _users = users;
    }

    public async Task<ReviewQueueResponse> Handle(GetReviewQueueQuery request, CancellationToken cancellationToken)
    {
        // Parameters were validated by GetReviewQueueQueryValidator (pipeline). 'me' needs an authenticated user id.
        Guid? assignee = null;
        if (!string.IsNullOrWhiteSpace(request.AssignedTo))
        {
            assignee = ReviewQueueParameterParser.IsMe(request.AssignedTo)
                ? request.CallerId ?? throw new ReviewUnauthorizedException("assignedTo=me requires an authenticated user with a guid identifier.")
                : Guid.Parse(request.AssignedTo);
        }

        var now = DateTime.UtcNow;
        // The active queue holds only NeedsReview and InReview. Finished reviews (Approved, Rejected) leave it and are
        // reachable only by asking for them explicitly with status=Approved / status=Rejected.
        var requested = ReviewQueueParameterParser.ParseEnums<ReviewStatus>(request.Status);
        IReadOnlyCollection<ReviewStatus> statuses = requested.Count > 0 ? requested : new[] { ReviewStatus.NeedsReview, ReviewStatus.InReview };
        var criteria = new ReviewQueueCriteria(
            statuses,
            ReviewQueueParameterParser.ParseEnums<ReviewReason>(request.Reason),
            assignee,
            request.Search,
            ReviewQueueParameterParser.ParseDate(request.UpdatedFrom),
            ReviewQueueParameterParser.ParseDate(request.UpdatedTo),
            request.SortBy?.ToLowerInvariant(),
            !string.Equals(request.SortDirection, "asc", StringComparison.OrdinalIgnoreCase),
            request.Page,
            request.PageSize,
            _scope is null ? null : (await _scope.ForAsync(ReviewPermissions.Read, cancellationToken)).Names);

        var result = await _reviews.QueryQueueAsync(request.TenantId, criteria, cancellationToken);
        var page = result.Items.Select(r => ToItem(r, now)).ToList();
        page = await WithNamesAsync(request.TenantId, page, cancellationToken);
        return new ReviewQueueResponse(page, result.Total, request.Page, request.PageSize, (long)request.Page * request.PageSize < result.Total);
    }

    /// <summary>Adds the assignee and lock owner names, looking each user up once per page.</summary>
    private async Task<List<ReviewQueueItemDto>> WithNamesAsync(Guid tenantId, List<ReviewQueueItemDto> page, CancellationToken cancellationToken)
    {
        if (_users is null)
        {
            return page;
        }

        var names = new Dictionary<Guid, string?>();
        foreach (var id in page.SelectMany(i => new[] { i.AssignedTo, i.LockedBy }).OfType<Guid>().Distinct())
        {
            var user = await _users.GetAsync(tenantId, id, cancellationToken);
            names[id] = user is { IsDeleted: false } ? user.Name : null;
        }

        string? NameOf(Guid? id) => id is { } value && names.TryGetValue(value, out var name) ? name : null;
        return page.Select(i => i with { AssignedToName = NameOf(i.AssignedTo), LockedByName = NameOf(i.LockedBy) }).ToList();
    }

    private static ReviewQueueItemDto ToItem(Review r, DateTime now) => new(
        r.Id, r.DocumentName, r.DocumentType, r.SchemaName, r.SchemaVersion, r.ReviewReason, r.IssueCount, r.OverallConfidence, r.ReviewStatus, r.UpdatedAt,
        r.AssignedTo, r.Lock is { } l && !l.IsExpired(now) ? l.LockedBy : null, DocumentId: r.DocumentId);
}

/// <summary>Filter semantics shared by the queue and the statistics (§2.9: counts equal queue totals).</summary>
public static class ReviewQueueFilter
{
    /// <summary>FR-011.1: only reviews whose schema the caller may read; null means all schemas.</summary>
    public static IEnumerable<Review> InSchemas(IEnumerable<Review> source, IReadOnlyCollection<string>? schemaNames) =>
        schemaNames is null
            ? source
            : source.Where(r => r.SchemaName is not null && schemaNames.Contains(r.SchemaName, StringComparer.OrdinalIgnoreCase));

    public static IEnumerable<Review> Apply(
        IEnumerable<Review> source,
        IReadOnlyCollection<ReviewStatus> statuses,
        IReadOnlyCollection<ReviewReason> reasons,
        Guid? assignee,
        string? search,
        DateTime? updatedFrom,
        DateTime? updatedTo)
    {
        if (statuses.Count > 0)
        {
            source = source.Where(r => statuses.Contains(r.ReviewStatus));
        }

        if (reasons.Count > 0)
        {
            source = source.Where(r => reasons.Contains(r.ReviewReason) || r.Reasons.Any(reasons.Contains));
        }

        if (assignee is { } a)
        {
            source = source.Where(r => r.AssignedTo == a);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            source = source.Where(r => r.DocumentName.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        if (updatedFrom is { } f)
        {
            source = source.Where(r => r.UpdatedAt >= f);
        }

        if (updatedTo is { } t)
        {
            source = source.Where(r => r.UpdatedAt <= t);
        }

        return source;
    }
}

public sealed record ReviewStatsResponse(
    IReadOnlyDictionary<string, int> ByStatus,
    IReadOnlyDictionary<string, int> ByReason,
    long? AverageReviewDurationSeconds,
    DateTime? OldestNeedsReviewAt);

public sealed record GetReviewStatsQuery(Guid TenantId) : IRequest<ReviewStatsResponse>;

public sealed class GetReviewStatsQueryHandler : IRequestHandler<GetReviewStatsQuery, ReviewStatsResponse>
{
    private readonly IReviewRepository _reviews;

    private readonly ICallerSchemaScope? _scope;

    public GetReviewStatsQueryHandler(IReviewRepository reviews, ICallerSchemaScope? scope = null)
    {
        _reviews = reviews;
        _scope = scope;
    }

    public async Task<ReviewStatsResponse> Handle(GetReviewStatsQuery request, CancellationToken cancellationToken)
    {
        var schemaNames = _scope is null ? null : (await _scope.ForAsync(ReviewPermissions.Read, cancellationToken)).Names;
        var data = await _reviews.GetStatsAsync(request.TenantId, schemaNames, cancellationToken);

        var byStatus = Enum.GetValues<ReviewStatus>().ToDictionary(s => s.ToString(), s => data.ByStatus.GetValueOrDefault(s));
        // A review counts under every reason that applies to it, matching the queue's `reason` filter.
        var byReason = Enum.GetValues<ReviewReason>().ToDictionary(s => s.ToString(), s => data.ByReason.GetValueOrDefault(s));
        long? average = data.DurationsSeconds.Count == 0 ? null : (long)Math.Round(data.DurationsSeconds.Average(), MidpointRounding.AwayFromZero);
        var needs = data.OldestNeedsReviewAt;
        return new ReviewStatsResponse(byStatus, byReason, average, needs);
    }
}
