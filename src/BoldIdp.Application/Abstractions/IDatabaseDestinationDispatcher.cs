namespace BoldIdp.Application.Abstractions;

public sealed record DatabaseTarget(string DbType, string Server, string Database, string User, string SecretReference, string Schema, string Table, bool IntegratedSecurity = false, bool TrustServerCertificate = false);

public sealed record ColumnMapping(string Source, string Target, string Type, bool IsPrimaryKey, string? Format = null);

/// <summary>Repeating rows (line items) written to a second table. Each row carries the parent's key value in <see cref="LinkColumn"/>.</summary>
public sealed record DatabaseChildTable(string Table, string LinkColumn, object? LinkValue, IReadOnlyList<ColumnMapping> Columns, IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows);

public sealed record DatabaseColumn(string Name, string Type, bool IsPrimaryKey);

public sealed record DatabaseOperationResult(bool Success, string Message);

public interface IDatabaseDestinationDispatcher
{
    Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken cancellationToken = default);

    /// <summary>Creates the table when missing (and adds missing columns when asked), then inserts one row, plus any child rows, in one transaction.</summary>
    Task<DatabaseOperationResult> InsertAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<ColumnMapping> columns, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default, bool addMissingColumns = false, DatabaseChildTable? child = null);
}
