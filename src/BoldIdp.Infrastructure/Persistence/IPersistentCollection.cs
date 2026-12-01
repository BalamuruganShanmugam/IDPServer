namespace BoldIdp.Infrastructure.Persistence;

/// <summary>One aggregate as seen by the persistence layer.</summary>
/// <param name="Id">Identifier, unique within the collection's kind.</param>
/// <param name="TenantId">Owning tenant, when the aggregate has one (stored for filtering and housekeeping).</param>
/// <param name="Entity">The aggregate itself.</param>
public sealed record PersistentItem(string Id, Guid? TenantId, object Entity);

/// <summary>
/// Implemented by each in-memory repository so its contents survive restarts: the repository stays the fast, in-process
/// working set and the database is the durable copy. At start-up the database rows are imported; while running, changes
/// (including in-place edits of returned objects) are detected by content hash and written back.
/// </summary>
public interface IPersistentCollection
{
    /// <summary>Stable kind name stored in the database, for example <c>review</c>. Never rename once released.</summary>
    string Kind { get; }

    /// <summary>The CLR type stored in this collection.</summary>
    Type EntityType { get; }

    /// <summary>A snapshot of the current aggregates.</summary>
    IReadOnlyCollection<PersistentItem> ExportItems();

    /// <summary>Loads stored aggregates into the collection (called once, before first use).</summary>
    void ImportItems(IReadOnlyCollection<PersistentItem> items);
}
