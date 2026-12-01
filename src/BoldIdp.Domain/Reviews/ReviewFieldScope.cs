namespace BoldIdp.Domain.Reviews;

/// <summary>
/// The review's fields as its schema sees them (S005R FR-7D.3, FR-7D.4), worked out by the application from the review's schema
/// package. <see cref="Visible"/>: the fields the reviewer sees; only these count in the stored summary and only these block
/// approval while still NeedsReview. <see cref="Required"/>: the fields the schema requires, including every cell of a required
/// table column; each blocks approval while empty, Missing or NeedsReview. <see cref="MissingRequired"/>: required schema fields
/// with no extracted field at all; each blocks approval as Missing. Matching is by field id, never by name, so an extracted name
/// such as "Invoice Number" still satisfies the schema's "InvoiceNumber".
/// </summary>
public sealed record ReviewFieldScope(IReadOnlySet<Guid> Visible, IReadOnlySet<Guid> Required, IReadOnlyCollection<string> MissingRequired)
{
    public static ReviewFieldScope VisibleOnly(IReadOnlySet<Guid> visible) => new(visible, new HashSet<Guid>(), Array.Empty<string>());
}
