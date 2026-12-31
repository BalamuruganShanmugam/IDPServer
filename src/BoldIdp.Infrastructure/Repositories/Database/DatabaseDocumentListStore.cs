using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ReviewStatus = BoldIdp.Domain.Reviews.ReviewStatus;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>Lists of documents in SQL. The same rules as <see cref="InMemoryDocumentListStore"/>; change both together.</summary>
public sealed class DatabaseDocumentListStore(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store) : IDocumentListStore
{
    private static readonly DocumentStatus[] Open = [DocumentStatus.Ready, DocumentStatus.ReviewRequired];
    private static readonly DocumentStatus[] NotProcessing = [.. Open, DocumentStatus.Completed, DocumentStatus.Rejected, DocumentStatus.Failed];

    public async Task<DocumentPage> GetPageAsync(DocumentPageRequest request, SchemaAccess access, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var visible = Visible(db, access);

        var byStatus = await visible.GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var inReview = await InReview(db, visible).CountAsync(cancellationToken);
        var states = byStatus.GroupBy(row => InMemoryDocumentListStore.StateOf(row.Key, null)).ToDictionary(g => g.Key, g => g.Sum(row => row.Count));
        if (inReview > 0)
        {
            states[DocumentListState.InReview] = inReview;
            states[DocumentListState.ReviewRequired] = states.GetValueOrDefault(DocumentListState.ReviewRequired) - inReview;
        }

        var matching = Filter(db, visible, request);
        var completed = matching.Where(x => x.Status == DocumentStatus.Completed);
        var approved = await completed.CountAsync(cancellationToken);
        var automatic = approved == 0 ? 0 : await AutoApproved(completed).CountAsync(cancellationToken);
        var result = request.Approval switch
        {
            "auto" => AutoApproved(completed),
            "reviewed" => completed.Where(x => !EF.Functions.Like((string)(object)x.AuditTrail, AutoApprovedAction)),
            _ => matching
        };
        var total = request.Approval switch { "auto" => automatic, "reviewed" => approved - automatic, _ => await matching.CountAsync(cancellationToken) };

        // The rows are chosen by the plain columns first, so sorting never carries the text and extracted values of every document.
        var ids = total == 0 ? [] : await result.OrderByDescending(x => x.UploadedAtUtc).ThenBy(x => x.Id).Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).Select(x => x.Id).ToListAsync(cancellationToken);
        var documents = await ReadAsync(db, ids, cancellationToken);
        var reviews = (await db.Reviews.AsNoTracking().Where(r => ids.Contains(r.DocumentId)).Select(r => new { r.Id, r.TenantId, r.DocumentId, r.ReviewStatus, r.UpdatedAt }).ToListAsync(cancellationToken))
            .OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).ToLookup(r => (r.TenantId, r.DocumentId));
        var newest = documents.Select(d => (d.Id, Review: reviews[(d.TenantId, d.Id)].FirstOrDefault())).Where(x => x.Review is not null).ToDictionary(x => x.Id, x => (x.Review!.Id, x.Review.ReviewStatus.ToString()));

        var values = await visible.Select(x => new { x.DocumentType, x.SchemaName, x.SourceSystem }).Distinct().ToListAsync(cancellationToken);
        return new DocumentPage(documents, newest, total, states, automatic, approved - automatic,
            InMemoryDocumentListStore.Distinct(values.Select(v => v.DocumentType)), InMemoryDocumentListStore.Distinct(values.Select(v => v.SchemaName)),
            InMemoryDocumentListStore.Distinct(values.Select(v => string.IsNullOrWhiteSpace(v.SourceSystem) ? "Upload" : v.SourceSystem)));
    }

    public async Task<IReadOnlyList<DocumentContext>> GetHeadersAsync(DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<DocumentStatus>? statuses, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var query = db.Documents.AsNoTracking();
        if (from is { } start) query = query.Where(x => x.UploadedAtUtc >= start);
        if (to is { } end) query = query.Where(x => x.UploadedAtUtc <= end);
        if (statuses is not null) query = query.Where(x => statuses.Contains(x.Status));
        return await query.OrderByDescending(x => x.UploadedAtUtc).ThenBy(x => x.Id).Select(x => new DocumentContext
        {
            Id = x.Id, TenantId = x.TenantId, OriginalFileName = x.OriginalFileName, FileName = x.FileName, DisplayFileName = x.DisplayFileName, SourceSystem = x.SourceSystem,
            CreatedBy = x.CreatedBy, CreatedAt = x.CreatedAt, CurrentStage = x.CurrentStage, Status = x.Status, UploadedAtUtc = x.UploadedAtUtc, UpdatedAtUtc = x.UpdatedAtUtc,
            DocumentType = x.DocumentType, SchemaName = x.SchemaName, SchemaVersion = x.SchemaVersion, ReviewAssignment = x.ReviewAssignment
        }).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DocumentContext>> GetNewestAsync(DocumentStatus status, int limit, SchemaAccess access, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var ids = await Visible(db, access).Where(x => x.Status == status).OrderByDescending(x => x.UploadedAtUtc).ThenBy(x => x.Id).Take(limit).Select(x => x.Id).ToListAsync(cancellationToken);
        return await ReadAsync(db, ids, cancellationToken);
    }

    public async Task<IReadOnlyList<DocumentContext>> GetManyAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await ReadAsync(db, ids.Distinct().ToList(), cancellationToken);
    }

    public async Task<IReadOnlyList<int>> CountPerDayAsync(IReadOnlyList<DateTimeOffset> starts, SchemaAccess access, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var counts = new List<int>();
        foreach (var start in starts)
        {
            var end = start.AddDays(1);
            counts.Add(await Visible(db, access).CountAsync(x => x.UploadedAtUtc >= start && x.UploadedAtUtc < end, cancellationToken));
        }

        return counts;
    }

    private const string AutoApprovedAction = "%\"" + HistoryEventTypes.AutoApproved + "\"%";

    // The history is stored as text; its action names are quoted, so no other value can match.
    private static IQueryable<DocumentContext> AutoApproved(IQueryable<DocumentContext> documents) =>
        documents.Where(x => EF.Functions.Like((string)(object)x.AuditTrail, AutoApprovedAction));

    /// <summary>A document not yet classified has no schema and is visible to everyone, as in <see cref="DocumentScope.Covers"/>.</summary>
    private static IQueryable<DocumentContext> Visible(BoldIdpDbContext db, SchemaAccess access)
    {
        var documents = db.Documents.AsNoTracking();
        if (access.Names is null) return documents;
        var names = access.Names.Select(name => name.ToLowerInvariant()).ToList();
        return documents.Where(x => x.SchemaName == null || x.SchemaName.Trim() == "" || names.Contains(x.SchemaName.ToLower()));
    }

    /// <summary>Open documents whose newest review is being worked on.</summary>
    private static IQueryable<DocumentContext> InReview(BoldIdpDbContext db, IQueryable<DocumentContext> documents) =>
        documents.Where(x => Open.Contains(x.Status) && db.Reviews.Where(r => r.TenantId == x.TenantId && r.DocumentId == x.Id)
            .OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Select(r => (ReviewStatus?)r.ReviewStatus).FirstOrDefault() == ReviewStatus.InReview);

    private static IQueryable<DocumentContext> Filter(BoldIdpDbContext db, IQueryable<DocumentContext> documents, DocumentPageRequest request)
    {
        documents = InMemoryDocumentListStore.ParseState(request.Status) switch
        {
            DocumentListState.InReview => InReview(db, documents),
            DocumentListState.ReviewRequired => documents.Where(x => Open.Contains(x.Status) && db.Reviews.Where(r => r.TenantId == x.TenantId && r.DocumentId == x.Id)
                .OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Select(r => (ReviewStatus?)r.ReviewStatus).FirstOrDefault() != ReviewStatus.InReview),
            DocumentListState.Completed => documents.Where(x => x.Status == DocumentStatus.Completed),
            DocumentListState.Rejected => documents.Where(x => x.Status == DocumentStatus.Rejected),
            DocumentListState.Failed => documents.Where(x => x.Status == DocumentStatus.Failed),
            DocumentListState.Processing => documents.Where(x => !NotProcessing.Contains(x.Status)),
            _ => documents
        };

        if (Value(request.Type) is { } type) documents = documents.Where(x => x.DocumentType != null && x.DocumentType.Trim().ToLower() == type);
        if (Value(request.Schema) is { } schema) documents = documents.Where(x => x.SchemaName != null && x.SchemaName.Trim().ToLower() == schema);
        if (Value(request.Source) is { } source)
        {
            documents = source == "upload"
                ? documents.Where(x => x.SourceSystem == null || x.SourceSystem.Trim() == "" || x.SourceSystem.Trim().ToLower() == source)
                : documents.Where(x => x.SourceSystem != null && x.SourceSystem.Trim().ToLower() == source);
        }

        if (Value(request.Search) is { } search)
        {
            documents = documents.Where(x => x.DisplayFileName.ToLower().Contains(search) || x.Id.ToString().ToLower().Contains(search) || x.CreatedBy.ToLower().Contains(search)
                || (x.DocumentType != null && x.DocumentType.ToLower().Contains(search)) || (x.SchemaName != null && x.SchemaName.ToLower().Contains(search)));
        }

        return documents;

        static string? Value(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().ToLowerInvariant();
    }

    private static async Task<IReadOnlyList<DocumentContext>> ReadAsync(BoldIdpDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        var found = await db.Documents.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        return ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await store.EnsureDatabaseReadyAsync(cancellationToken);
        return await contexts.CreateDbContextAsync(cancellationToken);
    }
}
