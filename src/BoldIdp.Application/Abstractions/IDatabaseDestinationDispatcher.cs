namespace BoldIdp.Application.Abstractions;

public sealed record DatabaseTarget(string DbType, string Server, string Database, string User, string SecretReference, string Schema, string Table, bool IntegratedSecurity = false, bool TrustServerCertificate = false);

/// <summary>
/// One field written to one column. <paramref name="Explicit"/> is false when the column name was not chosen but derived from the field
/// name: such a column is written only to a table Bold IDP manages (it creates the column); a table it does not manage is written only
/// in the columns the user chose.
/// </summary>
public sealed record ColumnMapping(string Source, string Target, string Type, bool IsPrimaryKey, string? Format = null, bool Explicit = true);

/// <summary>
/// One table written by a delivery. The main table has one row; a child table (a schema table or group, as in ABBYY FlexiCapture
/// database export) has one row per table row, each carrying the parent's key value in <see cref="LinkColumn"/>.
/// </summary>
/// <param name="CreateIfMissing">False when the user mapped the table as an existing table: if it is gone the delivery stops instead of creating it.</param>
/// <param name="LegacyManaged">Older "Create tables automatically" settings: the table is treated as managed even without the Bold IDP marker.</param>
public sealed record DatabaseTableWrite(
    string Table,
    IReadOnlyList<ColumnMapping> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    bool CreateIfMissing = true,
    bool LegacyManaged = false,
    string? LinkColumn = null,
    object? LinkValue = null);

/// <summary>Everything one delivery writes, in one transaction. A dry run checks and writes, then rolls back.</summary>
public sealed record DatabaseWrite(DatabaseTableWrite Main, IReadOnlyList<DatabaseTableWrite> Children, string? DocumentId = null, bool DryRun = false);

public sealed record DatabaseColumn(string Name, string Type, bool IsPrimaryKey);

/// <summary>A column as the export needs to know it: can it be left out (nullable or defaulted), or is it filled by the database.</summary>
public sealed record DatabaseColumnInfo(string Name, string Type, bool IsPrimaryKey, bool Nullable, bool HasDefault, bool Generated)
{
    /// <summary>An insert that leaves this column out fails.</summary>
    public bool Required => !Nullable && !HasDefault && !Generated;
}

/// <summary>A table's state: whether it exists and whether Bold IDP created (or was allowed to manage) it.</summary>
public sealed record DatabaseTableInfo(string Table, bool Exists, bool Managed, IReadOnlyList<DatabaseColumnInfo> Columns);

/// <summary>A structure change the user confirmed in the destination wizard, applied when the destination is saved.</summary>
/// <param name="Kind">"manage" (let Bold IDP manage an existing table), "renameTable" or "renameColumn" (managed tables only).</param>
/// <param name="Table">The table; for renameColumn, its name after any table rename in the same save.</param>
public sealed record DatabaseSchemaChange(string Kind, string Table, string? From = null, string? To = null);

public sealed record DatabaseOperationResult(bool Success, string Message);

/// <summary>A table in the destination's database schema, for picking it by name.</summary>
public sealed record DatabaseTableSummary(string Name, bool Managed);

/// <summary>
/// The hold on a destination's tables while an export writes (shared) or columns are renamed (alone). <see cref="Problem"/> says why it
/// was not given; then nothing may be written or renamed.
/// </summary>
public sealed class DestinationTablesHold(string? problem = null, Func<ValueTask>? release = null) : IAsyncDisposable
{
    public string? Problem { get; } = problem;

    public ValueTask DisposeAsync() => release?.Invoke() ?? ValueTask.CompletedTask;
}

public interface IDatabaseDestinationDispatcher
{
    /// <summary>
    /// Holds the tables of the destination's database schema until the result is disposed. Exports hold them together; a rename holds them
    /// alone, so it waits for running exports and exports wait for it. The hold lives in the destination's own database, so it also works
    /// between several servers. It waits at most <paramref name="wait"/>.
    /// </summary>
    Task<DestinationTablesHold> HoldTablesAsync(Guid tenantId, DatabaseTarget target, bool alone, TimeSpan wait, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DestinationTablesHold());

    Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    /// <summary>The tables in the database schema of <paramref name="target"/> (its Table is ignored), by name.</summary>
    Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    /// <summary>The state of the table named in <paramref name="target"/>.</summary>
    Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes one delivery in one transaction. A missing table is created (and marked as managed) when allowed. A managed table gets
    /// missing columns and replaces the document's earlier rows; a table Bold IDP does not manage is never altered: the delivery fails
    /// with a clear message when a mapped column is missing or a required column is not mapped.
    /// </summary>
    Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken cancellationToken = default);

    /// <summary>Applies confirmed structure changes in one transaction. Renames are allowed on managed tables only.</summary>
    Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken cancellationToken = default);
}
