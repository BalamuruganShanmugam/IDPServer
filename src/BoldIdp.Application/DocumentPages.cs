using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using IDocumentRepository = BoldIdp.Domain.IDocumentRepository;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.Application.Documents;

/// <summary>What the Documents page asks for. Type, schema and source are compared as whole values, search looks inside them.</summary>
/// <param name="Status">Processing, ReviewRequired, InReview, Completed, Rejected or Failed; null for all.</param>
/// <param name="Approval">"auto" or "reviewed": only completed documents approved that way; null for all.</param>
public sealed record DocumentPageRequest(int Page, int PageSize, string? Status = null, string? Search = null, string? Type = null, string? Schema = null, string? Source = null, string? Approval = null)
{
    public const int MaxPageSize = 200;
}

/// <summary>The state shown on the tabs of the Documents page: the document status, with an open review split into waiting and in review.</summary>
public enum DocumentListState { Processing, ReviewRequired, InReview, Completed, Rejected, Failed }

/// <summary>One page of documents with their newest review, and the counts over every document the caller may see.</summary>
public sealed record DocumentPage(
    IReadOnlyList<DocumentContext> Documents,
    IReadOnlyDictionary<Guid, (Guid Id, string Status)> Reviews,
    int Total,
    IReadOnlyDictionary<DocumentListState, int> States,
    int ApprovedAutomatically,
    int ApprovedByReview,
    IReadOnlyList<string> Types,
    IReadOnlyList<string> Schemas,
    IReadOnlyList<string> Sources);

/// <summary>
/// Lists of documents. The database answers them with paged queries and reads the large parts of a document (text, extracted values,
/// history) only for the rows it returns; loading every document for every list does not scale.
/// </summary>
public interface IDocumentListStore
{
    Task<DocumentPage> GetPageAsync(DocumentPageRequest request, SchemaAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// The documents received in a period, newest first, without text, extracted values and history. Statuses null means every status.
    /// </summary>
    Task<IReadOnlyList<DocumentContext>> GetHeadersAsync(DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<DocumentStatus>? statuses, CancellationToken cancellationToken = default);

    /// <summary>The newest documents of one status, complete.</summary>
    Task<IReadOnlyList<DocumentContext>> GetNewestAsync(DocumentStatus status, int limit, SchemaAccess access, CancellationToken cancellationToken = default);

    /// <summary>Complete documents by id, in the order of the ids; unknown ids are left out.</summary>
    Task<IReadOnlyList<DocumentContext>> GetManyAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>How many documents were received in each of the periods [start, start + 1 day).</summary>
    Task<IReadOnlyList<int>> CountPerDayAsync(IReadOnlyList<DateTimeOffset> starts, SchemaAccess access, CancellationToken cancellationToken = default);
}

/// <summary>The rules in memory, for the in-memory store. The database store answers the same questions in SQL and is tested against this one.</summary>
public sealed class InMemoryDocumentListStore(IDocumentRepository documents, IReviewRepository reviews) : IDocumentListStore
{
    public static DocumentListState StateOf(DocumentStatus status, string? reviewStatus) => status switch
    {
        DocumentStatus.Ready or DocumentStatus.ReviewRequired => reviewStatus == nameof(ReviewStatus.InReview) ? DocumentListState.InReview : DocumentListState.ReviewRequired,
        DocumentStatus.Completed => DocumentListState.Completed,
        DocumentStatus.Rejected => DocumentListState.Rejected,
        DocumentStatus.Failed => DocumentListState.Failed,
        _ => DocumentListState.Processing
    };

    public static DocumentListState? ParseState(string? status) =>
        Enum.TryParse<DocumentListState>(status?.Trim(), true, out var state) && Enum.IsDefined(state) ? state : null;

    public async Task<DocumentPage> GetPageAsync(DocumentPageRequest request, SchemaAccess access, CancellationToken cancellationToken = default)
    {
        var visible = (await documents.GetAllAsync(cancellationToken)).Where(d => DocumentScope.Covers(access, d)).ToList();
        var newest = await RepositoryInvestigation.ReviewIdsByDocumentAsync(reviews, visible, cancellationToken);
        DocumentListState State(DocumentContext d) => StateOf(d.Status, newest.TryGetValue(d.Id, out var review) ? review.Status : null);

        var state = ParseState(request.Status);
        var matching = visible.Where(d => (state is null || State(d) == state)
            && Same(d.DocumentType, request.Type) && Same(d.SchemaName, request.Schema)
            && Same(string.IsNullOrWhiteSpace(d.SourceSystem) ? "Upload" : d.SourceSystem, request.Source)
            && (string.IsNullOrWhiteSpace(request.Search) || new[] { d.DisplayFileName, d.Id.ToString(), d.DocumentType, d.SchemaName, d.CreatedBy }
                .Any(value => DocumentInboxSearch.Contains(value, request.Search.Trim())))).ToList();
        var approved = matching.Where(d => d.Status == DocumentStatus.Completed).ToLookup(IsAutoApproved);
        var result = request.Approval switch { "auto" => approved[true], "reviewed" => approved[false], _ => matching };
        var ordered = result.OrderByDescending(d => d.UploadedAtUtc).ThenBy(d => d.Id).ToList();
        var rows = ordered.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();

        return new DocumentPage(rows, newest.Where(r => rows.Any(d => d.Id == r.Key)).ToDictionary(r => r.Key, r => r.Value), ordered.Count,
            visible.GroupBy(State).ToDictionary(g => g.Key, g => g.Count()), approved[true].Count(), approved[false].Count(),
            Distinct(visible.Select(d => d.DocumentType)), Distinct(visible.Select(d => d.SchemaName)), Distinct(visible.Select(d => string.IsNullOrWhiteSpace(d.SourceSystem) ? "Upload" : d.SourceSystem)));

        static bool Same(string? value, string? wanted) => string.IsNullOrWhiteSpace(wanted) || string.Equals(value?.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<DocumentContext>> GetHeadersAsync(DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<DocumentStatus>? statuses, CancellationToken cancellationToken = default) =>
        (await documents.GetAllAsync(cancellationToken)).Where(d => (from is null || d.UploadedAtUtc >= from) && (to is null || d.UploadedAtUtc <= to) && (statuses is null || statuses.Contains(d.Status)))
            .OrderByDescending(d => d.UploadedAtUtc).ThenBy(d => d.Id).ToList();

    public async Task<IReadOnlyList<DocumentContext>> GetNewestAsync(DocumentStatus status, int limit, SchemaAccess access, CancellationToken cancellationToken = default) =>
        (await documents.GetAllAsync(cancellationToken)).Where(d => d.Status == status && DocumentScope.Covers(access, d)).OrderByDescending(d => d.UploadedAtUtc).ThenBy(d => d.Id).Take(limit).ToList();

    public async Task<IReadOnlyList<DocumentContext>> GetManyAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        var found = (await documents.GetAllAsync(cancellationToken)).Where(d => ids.Contains(d.Id)).ToDictionary(d => d.Id);
        return ids.Distinct().Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    public async Task<IReadOnlyList<int>> CountPerDayAsync(IReadOnlyList<DateTimeOffset> starts, SchemaAccess access, CancellationToken cancellationToken = default)
    {
        var received = (await documents.GetAllAsync(cancellationToken)).Where(d => DocumentScope.Covers(access, d)).Select(d => d.UploadedAtUtc).ToList();
        return starts.Select(start => received.Count(at => at >= start && at < start.AddDays(1))).ToList();
    }

    public static IReadOnlyList<string> Distinct(IEnumerable<string?> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsAutoApproved(DocumentContext document) => document.AuditTrail.Any(a => a.Action == HistoryEventTypes.AutoApproved);
}
