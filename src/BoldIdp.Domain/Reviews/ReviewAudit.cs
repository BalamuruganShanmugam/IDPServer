namespace BoldIdp.Domain.Reviews;

/// <summary>
/// Append-only audit entry (S-004R §8). Persistence-only model: no behaviour, never updated or deleted.
/// <see cref="Sequence"/> is assigned by the store and gives a stable order for equal timestamps.
/// </summary>
public sealed record ReviewAudit(
    Guid Id,
    Guid ReviewId,
    Guid TenantId,
    string EventType,
    Guid? UserId,
    DateTime OccurredAt,
    IReadOnlyDictionary<string, string> Metadata)
{
    public long Sequence { get; init; }

    /// <summary>First-class field reference of field-level events (FieldModified); null otherwise. Part of the signed payload.</summary>
    public Guid? FieldId { get; init; }

    /// <summary>Base64 HMAC-SHA256 over the immutable payload (excludes <see cref="Sequence"/>); null only for unsigned legacy entries.</summary>
    public string? Signature { get; init; }

    /// <summary>Identifier of the key that produced <see cref="Signature"/>, enabling key rotation.</summary>
    public string? SignatureKeyId { get; init; }
}
