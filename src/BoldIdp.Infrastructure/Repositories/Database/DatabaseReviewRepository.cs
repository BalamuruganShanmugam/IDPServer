using System.Runtime.CompilerServices;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BoldIdp.Infrastructure.Repositories.Database;

/// <summary>
/// Reviews: every plain value is a column (so the queue and the stats are SQL); the field lists and drafts are JSON columns; the lock is
/// three columns. Read and written on every call (no in-process copy). Every query is tenant-scoped.
/// <para>
/// <c>version</c> is the aggregate's change counter and a concurrency token: an update only succeeds while it still equals the value the
/// review was loaded with, so two server instances that load the same review can never overwrite each other.
/// </para>
/// </summary>
public sealed class DatabaseReviewRepository : IReviewRepository
{
    private const string VersionField = "_version";

    // The version each review instance was loaded (or last saved) at: an update is refused when the stored version has moved on.
    private readonly ConditionalWeakTable<Review, VersionBox> _loadedVersions = new();

    private sealed class VersionBox(long value)
    {
        public long Value = value;
    }

    private readonly IDbContextFactory<BoldIdpDbContext> _contexts;
    private readonly PersistentStateStore _store;

    public DatabaseReviewRepository(IDbContextFactory<BoldIdpDbContext> contexts, PersistentStateStore store)
    {
        _contexts = contexts;
        _store = store;
    }

    public async Task SaveAsync(Review review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        await using var db = await OpenAsync(cancellationToken);
        if (await db.Reviews.AnyAsync(x => x.Id == review.Id, cancellationToken))
        {
            throw new InvalidOperationException($"Review '{review.Id}' already exists.");
        }

        db.Reviews.Add(review);
        SetQueryColumns(db, review);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            var active = ActiveExtraction(review);
            if (active is { } extractionId
                && await db.Reviews.AsNoTracking().AnyAsync(x => x.TenantId == review.TenantId && EF.Property<Guid?>(x, "ActiveExtractionId") == extractionId, cancellationToken))
            {
                throw new DuplicateActiveReviewException(extractionId);
            }

            throw new InvalidOperationException($"Review '{review.Id}' already exists.", exception);
        }

        db.Entry(review).State = EntityState.Detached;
    }

    public async Task<Review?> GetAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var found = await db.Reviews.AsNoTracking().FirstOrDefaultAsync(x => x.Id == reviewId && x.TenantId == tenantId, cancellationToken);
        if (found is not null)
        {
            Remember(found, VersionOf(found));
        }

        return found;
    }

    public async Task<bool> UpdateAsync(Review review, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(review);
        await using var db = await OpenAsync(cancellationToken);

        // The caller's review is never attached to the context (a save must not change the caller's object). The stored row is loaded,
        // overwritten with the caller's values, and saved. EF sends UPDATE ... WHERE version = <the version the row had when this copy
        // was loaded>, so the row is only replaced if no other server changed it since.
        var stored = await db.Reviews.FirstOrDefaultAsync(x => x.Id == review.Id && x.TenantId == review.TenantId, cancellationToken);
        if (stored is null)
        {
            return false;
        }

        var current = VersionOf(review);
        var entry = db.Entry(stored);
        var storedVersion = entry.Property<long>(VersionField).CurrentValue;
        var loadedAt = _loadedVersions.TryGetValue(review, out var loaded) ? loaded.Value : storedVersion;
        if (storedVersion != loadedAt)
        {
            throw new ReviewConcurrencyException(); // another server saved this review after the caller loaded it
        }

        // Copy the plain columns one by one. EntityEntry.CurrentValues.SetValues would also try to write the lock's three values into the
        // stored lock object, which does not exist when the stored review is unlocked (acquiring a lock is exactly that case).
        foreach (var property in entry.Properties)
        {
            var metadata = property.Metadata;
            if (metadata.IsShadowProperty() || metadata.IsKey())
            {
                continue;
            }

            property.CurrentValue = metadata.PropertyInfo is { } info ? info.GetValue(review) : metadata.FieldInfo?.GetValue(review);
        }

        entry.Property<long>(VersionField).CurrentValue = current;
        entry.Property<long>(VersionField).OriginalValue = loadedAt;
        entry.Property(x => x.RowVersion).CurrentValue = review.RowVersion.ToArray();
        entry.Property(x => x.DraftData).CurrentValue = review.DraftData;
        entry.Property(x => x.ApprovedData).CurrentValue = review.ApprovedData;
        entry.Property<List<ReviewReason>>("_reasons").CurrentValue = review.Reasons.ToList();
        entry.Property<List<BoldIdp.Domain.DocumentExtractionField>>("_originalFields").CurrentValue = review.OriginalFields.ToList();
        SetLock(stored, review.Lock);
        SetQueryColumns(db, stored);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ReviewConcurrencyException();
        }

        Remember(review, current);
        return true;
    }

    // The lock is a get-only-from-outside property; the stored copy is set through its backing field.
    private static readonly System.Reflection.FieldInfo LockField =
        typeof(Review).GetField("<Lock>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    private static void SetLock(Review target, ReviewLock? value) => LockField.SetValue(target, value);

    public async Task<bool> DeleteAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var deleted = await db.Reviews.Where(x => x.Id == reviewId && x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }

    public async Task<bool> ExistsAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Reviews.AnyAsync(x => x.Id == reviewId && x.TenantId == tenantId, cancellationToken);
    }

    public async Task<IReadOnlyCollection<Review>> GetByDocumentIdAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var rows = await db.Reviews.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.DocumentId == documentId)
            .OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        return Loaded(rows);
    }

    public async Task<IReadOnlyCollection<Review>> ListAsync(Guid tenantId, ReviewStatus? status = null, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var query = db.Reviews.AsNoTracking().Where(x => x.TenantId == tenantId);
        if (status is { } value)
        {
            query = query.Where(x => x.ReviewStatus == value);
        }

        var rows = await query.OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        return Loaded(rows);
    }

    public async Task<IReadOnlyList<(Guid TenantId, Guid ReviewId)>> ListLockedAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var rows = await db.Reviews.AsNoTracking()
            .Where(x => x.Lock != null)
            .Select(x => new { x.TenantId, x.Id })
            .ToListAsync(cancellationToken);
        return rows.Select(x => (x.TenantId, x.Id)).ToList();
    }

    public async Task<bool> HasActiveForExtractionAsync(Guid tenantId, Guid extractionId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Reviews.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && EF.Property<Guid?>(x, "ActiveExtractionId") == extractionId, cancellationToken);
    }

    public async Task<bool> HasActiveForDocumentAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        return await db.Reviews.AsNoTracking().AnyAsync(
            x => x.TenantId == tenantId && x.DocumentId == documentId && (x.ReviewStatus == ReviewStatus.NeedsReview || x.ReviewStatus == ReviewStatus.InReview), cancellationToken);
    }

    /// <summary>Filters, sorts and pages in the database; only the requested page is read and deserialized.</summary>
    public async Task<ReviewQueuePage> QueryQueueAsync(Guid tenantId, ReviewQueueCriteria criteria, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var query = InSchemas(db.Reviews.AsNoTracking().Where(x => x.TenantId == tenantId), criteria.SchemaNames);

        if (criteria.Statuses.Count > 0)
        {
            var statuses = criteria.Statuses.ToArray();
            query = query.Where(x => statuses.Contains(x.ReviewStatus));
        }

        if (criteria.Reasons.Count > 0)
        {
            // A review matches when any requested reason is its main reason or is in its reason list (",0,4,").
            var reasons = criteria.Reasons.ToArray();
            var patterns = reasons.Select(x => "%," + (int)x + ",%").ToArray();
            query = query.Where(x => reasons.Contains(x.ReviewReason) || patterns.Any(p => EF.Functions.Like(EF.Property<string>(x, "ReasonList"), p)));
        }

        if (criteria.AssignedTo is { } assignee)
        {
            query = query.Where(x => x.AssignedTo == assignee);
        }

        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            var like = "%" + EscapeLike(criteria.Search) + "%";
            query = query.Where(x => EF.Functions.Like(x.DocumentName.ToLower(), like.ToLower(), "\\"));
        }

        if (criteria.UpdatedFrom is { } from)
        {
            query = query.Where(x => x.UpdatedAt >= from);
        }

        if (criteria.UpdatedTo is { } to)
        {
            query = query.Where(x => x.UpdatedAt <= to);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await Order(query, criteria.SortBy, criteria.Descending)
            .Skip((criteria.Page - 1) * criteria.PageSize)
            .Take(criteria.PageSize)
            .ToListAsync(cancellationToken);
        return new ReviewQueuePage(Loaded(rows).ToList(), total);
    }

    // Same order as ReviewQueueOrdering (priority weight 0 = ClassificationUncertain/MissingRequiredField), ending in Id.
    private static IQueryable<Review> Order(IQueryable<Review> source, string? sortBy, bool descending)
    {
        var uncertain = ReviewReason.ClassificationUncertain;
        var missing = ReviewReason.MissingRequiredField;
        IOrderedQueryable<Review> ordered;
        switch (sortBy)
        {
            case null:
                ordered = (descending ? source.OrderByDescending(x => x.CreatedAt) : source.OrderBy(x => x.CreatedAt))
                    .ThenBy(x => x.ReviewReason == uncertain || x.ReviewReason == missing ? 0 : 1).ThenByDescending(x => x.IssueCount);
                break;
            case ReviewQueueSort.Priority:
                ordered = descending
                    ? source.OrderBy(x => x.ReviewReason == uncertain || x.ReviewReason == missing ? 0 : 1).ThenByDescending(x => x.IssueCount).ThenBy(x => x.CreatedAt)
                    : source.OrderByDescending(x => x.ReviewReason == uncertain || x.ReviewReason == missing ? 0 : 1).ThenBy(x => x.IssueCount).ThenByDescending(x => x.CreatedAt);
                break;
            case ReviewQueueSort.IssueCount:
                ordered = descending ? source.OrderByDescending(x => x.IssueCount) : source.OrderBy(x => x.IssueCount);
                break;
            case ReviewQueueSort.Confidence:
                ordered = descending ? source.OrderByDescending(x => x.OverallConfidence) : source.OrderBy(x => x.OverallConfidence);
                break;
            case ReviewQueueSort.DocumentName:
                ordered = descending ? source.OrderByDescending(x => x.DocumentName.ToLower()) : source.OrderBy(x => x.DocumentName.ToLower());
                break;
            default:
                ordered = descending ? source.OrderByDescending(x => x.UpdatedAt) : source.OrderBy(x => x.UpdatedAt);
                break;
        }

        return ordered.ThenBy(x => x.Id);
    }

    // Same rule as ReviewQueueFilter.InSchemas: null is all schemas; a review without a schema is covered only by all.
    private static IQueryable<Review> InSchemas(IQueryable<Review> source, IReadOnlyCollection<string>? schemaNames)
    {
        if (schemaNames is null)
        {
            return source;
        }

        var names = schemaNames.Select(n => n.ToLower()).Distinct().ToArray();
        return source.Where(x => x.SchemaName != null && names.Contains(x.SchemaName.ToLower()));
    }

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    public Task<ReviewStatsData> GetStatsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        GetStatsAsync(tenantId, null, cancellationToken);

    public async Task<ReviewStatsData> GetStatsAsync(Guid tenantId, IReadOnlyCollection<string>? schemaNames, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        var rows = InSchemas(db.Reviews.AsNoTracking().Where(x => x.TenantId == tenantId), schemaNames);

        var statusCounts = await rows.GroupBy(x => x.ReviewStatus).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var byStatus = Enum.GetValues<ReviewStatus>().ToDictionary(x => x, x => statusCounts.FirstOrDefault(c => c.Key == x)?.Count ?? 0);

        // A review counts under every reason that applies to it, the same rule as the queue's reason filter.
        var byReason = new Dictionary<ReviewReason, int>();
        foreach (var reason in Enum.GetValues<ReviewReason>())
        {
            var pattern = "%," + (int)reason + ",%";
            byReason[reason] = await rows.CountAsync(x => x.ReviewReason == reason || EF.Functions.Like(EF.Property<string>(x, "ReasonList"), pattern), cancellationToken);
        }

        var spans = await rows
            .Where(x => (x.ReviewStatus == ReviewStatus.Approved || x.ReviewStatus == ReviewStatus.Rejected) && x.StartedAt != null && x.CompletedAt != null)
            .Select(x => new { x.StartedAt, x.CompletedAt })
            .ToListAsync(cancellationToken);
        var durations = spans.Select(x => (x.CompletedAt!.Value - x.StartedAt!.Value).TotalSeconds).ToList();

        var oldest = await rows.Where(x => x.ReviewStatus == ReviewStatus.NeedsReview).Select(x => (DateTime?)x.CreatedAt).MinAsync(cancellationToken);
        return new ReviewStatsData(byStatus, byReason, durations, oldest);
    }

    private static Guid? ActiveExtraction(Review review) =>
        review.ReviewStatus is ReviewStatus.NeedsReview or ReviewStatus.InReview ? review.ExtractionId : null;

    // ",0,4," so a reason filter is a plain LIKE on the column.
    private static string ReasonList(Review review) =>
        "," + string.Join(",", review.Reasons.Select(x => (int)x).Distinct().OrderBy(x => x)) + ",";

    private async Task<BoldIdpDbContext> OpenAsync(CancellationToken cancellationToken)
    {
        await _store.EnsureDatabaseReadyAsync(cancellationToken);
        return await _contexts.CreateDbContextAsync(cancellationToken);
    }

    /// <summary>The two helper columns that let the database find active reviews and reasons without reading the review.</summary>
    private static void SetQueryColumns(BoldIdpDbContext db, Review review)
    {
        var entry = db.Entry(review);
        entry.Property<Guid?>("ActiveExtractionId").CurrentValue = ActiveExtraction(review);
        entry.Property<string>("ReasonList").CurrentValue = ReasonList(review);
    }

    /// <summary>Remembers the version each loaded review was read at, so the next save can tell whether another server changed it.</summary>
    private IReadOnlyCollection<Review> Loaded(IReadOnlyCollection<Review> reviews)
    {
        foreach (var review in reviews)
        {
            Remember(review, VersionOf(review));
        }

        return reviews;
    }

    private void Remember(Review review, long version)
    {
        var box = _loadedVersions.GetValue(review, _ => new VersionBox(version));
        box.Value = version;
    }

    /// <summary>The aggregate's counter (empty until the first event is raised).</summary>
    private static long VersionOf(Review review) =>
        review.RowVersion is { Length: >= 8 } bytes ? BitConverter.ToInt64(bytes, 0) : 0;
}
