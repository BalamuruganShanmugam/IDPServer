using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Abstractions.Repositories;

/// <summary>Append-only audit store: there is intentionally no update or delete operation.</summary>
public interface IReviewAuditRepository
{
    /// <summary>Appends an entry and returns it as stored (with its sequence).</summary>
    Task<ReviewAudit> StoreAuditAsync(ReviewAudit entry, CancellationToken cancellationToken = default);

    /// <summary>Entries of one review in chronological (ascending) order.</summary>
    Task<IReadOnlyList<ReviewAudit>> GetAuditHistoryAsync(Guid tenantId, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>Tenant entries filtered by any combination of the criteria, ascending.</summary>
    Task<IReadOnlyList<ReviewAudit>> GetAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default);

    /// <summary>Number of tenant entries matching the criteria, ignoring <see cref="ReviewAuditQuery.Skip"/>/<see cref="ReviewAuditQuery.Take"/>.</summary>
    Task<int> CountAuditEntriesAsync(Guid tenantId, ReviewAuditQuery query, CancellationToken cancellationToken = default);
}

public sealed record ReviewAuditQuery(
    Guid? ReviewId = null,
    string? EventType = null,
    Guid? UserId = null,
    DateTime? From = null,
    DateTime? To = null,
    Guid? FieldId = null,
    int? Skip = null,
    int? Take = null);
