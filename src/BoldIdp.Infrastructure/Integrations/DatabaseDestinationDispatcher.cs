namespace BoldIdp.Infrastructure.Integrations;

using System.Data.Common;
using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using Microsoft.Data.SqlClient;
using Npgsql;

/// <summary>
/// Writes deliveries to SQL Server and PostgreSQL.
/// <para>Safety model: a table Bold IDP created carries a marker (a SQL Server extended property, a PostgreSQL table comment) and is
/// "managed": Bold IDP may add, rename and fill its columns, and it adds <see cref="DocumentIdColumn"/> so a re-export replaces the
/// document's earlier rows instead of adding duplicates. Any other table is never altered: a delivery writes only the columns the user
/// chose and stops with a clear message when the table no longer fits the mapping. The user can let Bold IDP manage an existing table.</para>
/// </summary>
public sealed class DatabaseDestinationDispatcher : IDatabaseDestinationDispatcher
{
    /// <summary>The marker name (SQL Server extended property) and comment tag (PostgreSQL) of a managed table.</summary>
    public const string ManagedMarker = "BoldIdpManaged";

    /// <summary>Added to managed tables: the document a row came from. A re-export deletes the document's rows first.</summary>
    public const string DocumentIdColumn = "IdpDocumentId";

    /// <summary>Added to managed child tables: the row's position in its schema table (1, 2, 3...).</summary>
    public const string RowNumberColumn = "IdpRowNumber";

    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex SqlType = new(@"^[A-Za-z]+(\(\s*(\d+|max)(\s*,\s*\d+)?\s*\))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ISecretResolver _secrets;
    private readonly Func<DatabaseTarget, CancellationToken, Task<DbConnection>>? _connect;

    public DatabaseDestinationDispatcher(ISecretResolver secrets) => _secrets = secrets;

    /// <summary>Tests: opens connections with <paramref name="connect"/> instead of the SQL Server and PostgreSQL drivers.</summary>
    internal DatabaseDestinationDispatcher(ISecretResolver secrets, Func<DatabaseTarget, CancellationToken, Task<DbConnection>> connect)
    {
        _secrets = secrets;
        _connect = connect;
    }

    public static bool IsPostgres(string dbType) => dbType.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase);

    public static bool IsValidIdentifier(string name) => Identifier.IsMatch(name);

    public static bool IsValidSqlType(string type) => SqlType.IsMatch(type.Trim());

    public static bool IsReserved(string column) =>
        column.Equals(DocumentIdColumn, StringComparison.OrdinalIgnoreCase) || column.Equals(RowNumberColumn, StringComparison.OrdinalIgnoreCase);

    public static string Quote(string dbType, string identifier) =>
        IsPostgres(dbType) ? $"\"{identifier}\"" : $"[{identifier}]";

    public async Task<DatabaseOperationResult> TestAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct = default)
    {
        try
        {
            await using var connection = await OpenAsync(tenantId, target, ct);
            return new DatabaseOperationResult(true, $"Connected to {target.Database}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DatabaseOperationResult(false, Describe(ex));
        }
    }

    public async Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct = default)
    {
        var info = await InspectTableAsync(tenantId, target, ct);
        return info.Columns.Select(c => new DatabaseColumn(c.Name, c.Type, c.IsPrimaryKey)).ToList();
    }

    public async Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct = default)
    {
        if (!IsValidIdentifier(target.Schema)) throw new ArgumentException("Schema name is not valid.");
        await using var connection = await OpenAsync(tenantId, target, ct);
        await using var command = connection.CreateCommand();
        AddParameter(command, "schema", target.Schema);
        command.CommandText = IsPostgres(target.DbType)
            ? """
              SELECT c.relname, COALESCE(obj_description(c.oid, 'pg_class'), '') LIKE '%BoldIdpManaged%'
              FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
              WHERE n.nspname = @schema AND c.relkind IN ('r', 'p')
              ORDER BY c.relname
              """
            : """
              SELECT t.name, CASE WHEN EXISTS (SELECT 1 FROM sys.extended_properties ep WHERE ep.class = 1 AND ep.minor_id = 0
                AND ep.major_id = t.object_id AND ep.name = N'BoldIdpManaged') THEN 1 ELSE 0 END
              FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
              WHERE s.name = @schema
              ORDER BY t.name
              """;
        var tables = new List<DatabaseTableSummary>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) tables.Add(new DatabaseTableSummary(reader.GetString(0), Convert.ToBoolean(reader.GetValue(1))));
        return tables;
    }

    public async Task<DatabaseTableInfo> InspectTableAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct = default)
    {
        RequireIdentifiers(target);
        await using var connection = await OpenAsync(tenantId, target, ct);
        return await InspectAsync(connection, null, target, target.Table, ct);
    }

    public async Task<DatabaseOperationResult> WriteAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken ct = default)
    {
        if (!IsValidIdentifier(target.Schema)) return Fail("The database schema name is not valid.");
        var invalid = Validate(write.Main) ?? write.Children.Select(Validate).FirstOrDefault(m => m is not null);
        if (invalid is not null) return Fail(invalid);

        // Exports run in parallel: two first exports may both create the same table, or add the same column. The one that loses
        // rolls back and tries again, and then finds the table (or column) the other one made.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await WriteOnceAsync(tenantId, target, write, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 3 && IsConcurrentSchemaChange(ex))
            {
                await Task.Delay(100 * attempt, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Fail(Describe(ex));
            }
        }
    }

    /// <summary>Another session created the table or column first (or is registering the same marker).</summary>
    internal static bool IsConcurrentSchemaChange(Exception ex) => ex switch
    {
        SqlException sql => sql.Number is 2714 or 2705 or 15233 or 1913,
        NpgsqlException pg when pg.SqlState is "42P07" or "42701" or "23505" or "42710" => true,
        _ => ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase),
    };

    private async Task<DatabaseOperationResult> WriteOnceAsync(Guid tenantId, DatabaseTarget target, DatabaseWrite write, CancellationToken ct)
    {
        {
            await using var connection = await OpenAsync(tenantId, target, ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            var report = new List<string>();

            var main = await PrepareAsync(connection, tx, target, write.Main, isChild: false, ct);
            if (main.Error is not null) return Fail(main.Error);
            var children = new List<Prepared>();
            foreach (var child in write.Children)
            {
                var prepared = await PrepareAsync(connection, tx, target, child, isChild: true, ct);
                if (prepared.Error is not null) return Fail(prepared.Error);
                if (prepared.Columns.Count > 0) children.Add(prepared);
            }

            // A re-export of the same document replaces its rows in managed tables (children first; there are no foreign keys).
            foreach (var p in children.Append(main))
            {
                if (!p.Managed || write.DocumentId is null) continue;
                var removed = await ExecuteAsync(connection, tx, $"DELETE FROM {p.Qualified} WHERE {Quote(target.DbType, DocumentIdColumn)} = @doc", cmd => AddParameter(cmd, "doc", write.DocumentId), ct);
                if (removed > 0) report.Add($"replaced {removed} earlier row(s) of this document in {target.Schema}.{p.Write.Table}");
            }

            var unreadable = new List<string>();
            await InsertRowsAsync(connection, tx, target, main, write.DocumentId, unreadable, ct);
            report.Insert(0, $"{main.Write.Rows.Count} row(s) into {target.Schema}.{main.Write.Table}");
            foreach (var p in children)
            {
                await InsertRowsAsync(connection, tx, target, p, write.DocumentId, unreadable, ct);
                report.Add($"{p.Write.Rows.Count} row(s) into {target.Schema}.{p.Write.Table}");
            }

            report.AddRange(children.Prepend(main).SelectMany(p => p.Notes));
            if (unreadable.Count > 0)
                report.Add($"{unreadable.Count} value(s) could not be read for their column and were left empty: {string.Join(", ", unreadable.Take(5))}{(unreadable.Count > 5 ? ", ..." : string.Empty)}");
            if (write.DryRun)
            {
                await tx.RollbackAsync(ct);
                return new DatabaseOperationResult(true, $"Check passed: would write {string.Join("; ", report)}. Nothing was saved.");
            }

            await tx.CommitAsync(ct);
            return new DatabaseOperationResult(true, $"Wrote {string.Join("; ", report)}.");
        }
    }

    public async Task<DatabaseOperationResult> ApplyChangesAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<DatabaseSchemaChange> changes, CancellationToken ct = default)
    {
        if (changes.Count == 0) return new DatabaseOperationResult(true, "No changes.");
        try
        {
            if (!IsValidIdentifier(target.Schema)) return Fail("The database schema name is not valid.");
            foreach (var c in changes)
            {
                if (!IsValidIdentifier(c.Table)) return Fail($"'{c.Table}' is not a valid table name.");
                if (c.Kind is "renameTable" or "renameColumn" && (c.From is null || c.To is null || !IsValidIdentifier(c.From) || !IsValidIdentifier(c.To)))
                    return Fail($"The rename in {c.Table} needs valid old and new names.");
                if (c.Kind == "renameColumn" && IsReserved(c.To!)) return Fail($"{c.To} is a reserved column name.");
                if (c.Kind is not ("manage" or "renameTable" or "renameColumn")) return Fail($"Unknown change '{c.Kind}'.");
            }

            await using var connection = await OpenAsync(tenantId, target, ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            var done = new List<string>();
            // Manage first, then table renames, then column renames (which name the table after its rename).
            foreach (var c in changes.OrderBy(c => c.Kind switch { "manage" => 0, "renameTable" => 1, _ => 2 }))
            {
                switch (c.Kind)
                {
                    case "manage":
                        {
                            var info = await InspectAsync(connection, tx, target, c.Table, ct);
                            if (!info.Exists) return Fail($"Table {target.Schema}.{c.Table} does not exist.");
                            if (!info.Managed) await MarkManagedAsync(connection, tx, target, c.Table, ct);
                            done.Add($"Bold IDP now manages {target.Schema}.{c.Table}");
                            break;
                        }

                    case "renameTable":
                        {
                            var from = await InspectAsync(connection, tx, target, c.From!, ct);
                            var to = await InspectAsync(connection, tx, target, c.To!, ct);
                            if (!from.Exists && to.Exists) break; // already renamed by an earlier attempt of this save
                            if (!from.Exists) return Fail($"Table {target.Schema}.{c.From} does not exist.");
                            if (!from.Managed) return Fail($"Table {target.Schema}.{c.From} was not created by Bold IDP, so it is not renamed.");
                            if (to.Exists) return Fail($"Table {target.Schema}.{c.To} already exists.");
                            await ExecuteAsync(connection, tx, IsPostgres(target.DbType)
                                ? $"ALTER TABLE {Qualify(target, c.From!)} RENAME TO {Quote(target.DbType, c.To!)}"
                                : $"EXEC sp_rename N'{target.Schema}.{c.From}', N'{c.To}'", null, ct);
                            done.Add($"renamed table {c.From} to {c.To}");
                            break;
                        }

                    case "renameColumn":
                        {
                            var info = await InspectAsync(connection, tx, target, c.Table, ct);
                            if (!info.Exists) return Fail($"Table {target.Schema}.{c.Table} does not exist.");
                            if (!info.Managed) return Fail($"Table {target.Schema}.{c.Table} was not created by Bold IDP, so its columns are not renamed.");
                            var hasFrom = info.Columns.Any(x => x.Name.Equals(c.From, StringComparison.OrdinalIgnoreCase));
                            var hasTo = info.Columns.Any(x => x.Name.Equals(c.To, StringComparison.OrdinalIgnoreCase));
                            if (!hasFrom && hasTo) break; // already renamed
                            if (!hasFrom) return Fail($"Column {c.From} is not in {target.Schema}.{c.Table}.");
                            if (hasTo && !c.From!.Equals(c.To, StringComparison.OrdinalIgnoreCase)) return Fail($"Column {c.To} already exists in {target.Schema}.{c.Table}.");
                            // The column as the table spells it (PostgreSQL names are case-sensitive).
                            var actual = info.Columns.First(x => x.Name.Equals(c.From, StringComparison.OrdinalIgnoreCase)).Name;
                            await ExecuteAsync(connection, tx, IsPostgres(target.DbType)
                                ? $"ALTER TABLE {Qualify(target, c.Table)} RENAME COLUMN {Quote(target.DbType, actual)} TO {Quote(target.DbType, c.To!)}"
                                : $"EXEC sp_rename N'{target.Schema}.{c.Table}.{actual}', N'{c.To}', N'COLUMN'", null, ct);
                            done.Add($"renamed column {c.Table}.{c.From} to {c.To}");
                            break;
                        }
                }
            }

            await tx.CommitAsync(ct);
            return new DatabaseOperationResult(true, done.Count == 0 ? "No changes were needed." : $"Done: {string.Join("; ", done)}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fail(Describe(ex));
        }
    }

    public async Task<DestinationTablesHold> HoldTablesAsync(Guid tenantId, DatabaseTarget target, bool alone, TimeSpan wait, CancellationToken ct = default)
    {
        const string busy = "The tables are being changed or written to right now. Try again in a moment.";
        DbConnection? connection = null;
        try
        {
            if (!IsValidIdentifier(target.Schema)) return new DestinationTablesHold("The database schema name is not valid.");
            connection = await OpenAsync(tenantId, target, ct);
            // The lock belongs to this transaction: it ends with it, also when the connection breaks or a pooler sits in between.
            var tx = await connection.BeginTransactionAsync(ct);
            var ms = (int)Math.Max(1, wait.TotalMilliseconds);
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandTimeout = ms / 1000 + 10;
            AddParameter(command, "name", $"BoldIdp tables {target.Schema.ToLowerInvariant()}");
            if (IsPostgres(target.DbType))
            {
                await ExecuteAsync(connection, tx, $"SET LOCAL lock_timeout = {ms}", null, ct);
                command.CommandText = $"SELECT pg_advisory_xact_lock{(alone ? string.Empty : "_shared")}(hashtextextended(@name, 0))";
                await command.ExecuteNonQueryAsync(ct);
            }
            else
            {
                AddParameter(command, "wait", ms);
                command.CommandText = $"""
                    DECLARE @r int;
                    EXEC @r = sys.sp_getapplock @Resource = @name, @LockMode = N'{(alone ? "Exclusive" : "Shared")}', @LockOwner = N'Transaction', @LockTimeout = @wait;
                    SELECT @r;
                    """;
                if (Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture) < 0)
                {
                    await connection.DisposeAsync();
                    return new DestinationTablesHold(busy);
                }
            }

            var held = connection;
            return new DestinationTablesHold(null, () => held.DisposeAsync());
        }
        catch (Exception ex)
        {
            if (connection is not null) await connection.DisposeAsync();
            if (ex is OperationCanceledException) throw;
            return new DestinationTablesHold(ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } ? busy : Describe(ex));
        }
    }

    // ---- delivery ------------------------------------------------------------------------------------------------

    /// <summary>A table ready to receive rows: created or extended when managed, checked when not.</summary>
    private sealed record Prepared(DatabaseTableWrite Write, string Qualified, bool Managed, bool IsChild, IReadOnlyList<ColumnMapping> Columns, IReadOnlySet<string> TextColumns, IReadOnlyList<string> Notes, string? Error = null)
    {
        /// <summary>The conversion each typed column needs (number, integer, date, boolean), by the column's type in the table.</summary>
        public IReadOnlyDictionary<string, string> Kinds { get; init; } = new Dictionary<string, string>();

        /// <summary>The key column as the table spells it.</summary>
        public string? Link { get; init; }
    }

    private static DatabaseOperationResult Fail(string message) => new(false, message);

    private static string? Validate(DatabaseTableWrite t)
    {
        if (!IsValidIdentifier(t.Table)) return $"'{t.Table}' is not a valid table name.";
        if (t.LinkColumn is not null && !IsValidIdentifier(t.LinkColumn)) return $"'{t.LinkColumn}' is not a valid column name.";
        foreach (var c in t.Columns)
        {
            if (!IsValidIdentifier(c.Target)) return $"'{c.Target}' is not a valid column name.";
            if (!IsValidSqlType(c.Type)) return $"'{c.Type}' is not a valid column type.";
            if (IsReserved(c.Target)) return $"{c.Target} in {t.Table} is a column Bold IDP keeps for itself; choose another column.";
            if (c.Explicit && t.LinkColumn is not null && c.Target.Equals(t.LinkColumn, StringComparison.OrdinalIgnoreCase))
                return $"{c.Target} is the key column of {t.Table}; choose another column for {c.Source}.";
        }

        var duplicate = t.Columns.Where(c => c.Explicit).GroupBy(c => c.Target, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return duplicate is null ? null : $"More than one field is written to column {duplicate.Key} of {t.Table}.";
    }

    private async Task<Prepared> PrepareAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, DatabaseTableWrite t, bool isChild, CancellationToken ct)
    {
        var db = target.DbType;
        var qualified = Qualify(target, t.Table);
        var name = $"{target.Schema}.{t.Table}";
        var notes = new List<string>();
        var info = await InspectAsync(connection, tx, target, t.Table, ct);
        var managed = info.Managed || (info.Exists && t.LegacyManaged);
        var link = t.LinkColumn is null ? null : new ColumnMapping(t.LinkColumn, t.LinkColumn, IsPostgres(db) ? "varchar(200)" : "nvarchar(200)", false);
        var system = isChild
            ? new[] { (DocumentIdColumn, DocIdType(db)), (RowNumberColumn, "int") }
            : new[] { (DocumentIdColumn, DocIdType(db)) };

        if (!info.Exists)
        {
            if (!t.CreateIfMissing)
                return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                    $"Table {name} does not exist. It was set up as an existing table, so it is not created; open the destination to check the table name.");
            var columns = UniqueTargets(t.Columns, link);
            if (columns.Count == 0 && !isChild) return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes, $"No fields are written to {name}; include at least one field.");
            if (columns.Count == 0) return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes);
            var defs = (link is null ? Array.Empty<string>() : [$"{Quote(db, link.Target)} {link.Type}"])
                .Concat(columns.Select(c => $"{Quote(db, c.Target)} {c.Type.Trim()} NULL"))
                .Concat(system.Select(s => $"{Quote(db, s.Item1)} {s.Item2} NULL"));
            await ExecuteAsync(connection, tx, $"CREATE TABLE {qualified} ({string.Join(", ", defs)})", null, ct);
            await MarkManagedAsync(connection, tx, target, t.Table, ct);
            notes.Add($"created table {name}");
            info = await InspectAsync(connection, tx, target, t.Table, ct);
            return Ready(t, qualified, managed: true, isChild, columns, info, notes);
        }

        if (managed)
        {
            var columns = UniqueTargets(t.Columns, link);
            if (columns.Count == 0 && !isChild) return new Prepared(t, qualified, true, isChild, [], new HashSet<string>(), notes, $"No fields are written to {name}; include at least one field.");
            if (columns.Count == 0) return new Prepared(t, qualified, true, isChild, [], new HashSet<string>(), notes);
            var have = new HashSet<string>(info.Columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            var added = new List<string>();
            foreach (var (column, type) in (link is null ? [] : new[] { (link.Target, link.Type) }).Concat(columns.Select(c => (c.Target, c.Type.Trim()))).Concat(system))
            {
                if (!have.Add(column)) continue;
                await ExecuteAsync(connection, tx, $"ALTER TABLE {qualified} {(IsPostgres(db) ? "ADD COLUMN" : "ADD")} {Quote(db, column)} {type} NULL", null, ct);
                if (!IsReserved(column)) added.Add(column);
            }

            if (added.Count > 0) notes.Add($"added column(s) {string.Join(", ", added)} to {name}");
            info = await InspectAsync(connection, tx, target, t.Table, ct);
            return Ready(t, qualified, managed: true, isChild, columns, info, notes);
        }

        // Not managed: write only the columns the user chose, and change nothing about the table.
        var chosen = t.Columns.Where(c => c.Explicit).ToList();
        if (chosen.Count == 0)
        {
            return isChild
                ? new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes)
                : new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                    $"No fields are mapped to columns of {name}. The table was not created by Bold IDP, so open the destination and choose its columns, or let Bold IDP manage it.");
        }

        if (isChild && link is null)
            return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                $"{name} needs a key column that links its rows to the document. Choose one in the destination, or let Bold IDP manage the table.");
        var byName = info.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var written = chosen.Select(c => c.Target).Concat(link is null ? [] : [link.Target]).ToList();
        var missing = written.Where(c => !byName.ContainsKey(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
            return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                $"{name} has no column {string.Join(", ", missing)}. The table was not created by Bold IDP, so its columns are not changed: map other columns or let Bold IDP manage the table.");
        var generated = written.Where(c => byName[c].Generated).ToList();
        if (generated.Count > 0)
            return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                $"{string.Join(", ", generated)} in {name} is filled by the database and cannot be written; map another column.");
        var writtenSet = new HashSet<string>(written, StringComparer.OrdinalIgnoreCase);
        var required = info.Columns.Where(c => c.Required && !writtenSet.Contains(c.Name)).Select(c => c.Name).ToList();
        if (required.Count > 0)
            return new Prepared(t, qualified, false, isChild, [], new HashSet<string>(), notes,
                $"{name} needs a value in {string.Join(", ", required)}, but no field is mapped to {(required.Count == 1 ? "it" : "them")}. Map a field to {(required.Count == 1 ? "it" : "each")} in the destination.");
        return Ready(t, qualified, managed: false, isChild, chosen, info, notes);
    }

    private static Prepared Ready(DatabaseTableWrite t, string qualified, bool managed, bool isChild, IReadOnlyList<ColumnMapping> columns, DatabaseTableInfo info, List<string> notes)
    {
        // Columns are written as the table spells them: PostgreSQL names are case-sensitive, so "vendor" must become "Vendor".
        var actual = info.Columns.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);
        var spelled = columns.Select(c => actual.TryGetValue(c.Target, out var a) ? c with { Target = a.Name } : c).ToList();
        var text = new HashSet<string>(info.Columns.Where(c => c.Type.Contains("char", StringComparison.OrdinalIgnoreCase) || c.Type.Contains("text", StringComparison.OrdinalIgnoreCase)).Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var kinds = info.Columns.Select(c => (c.Name, Kind: KindOf(c.Type))).Where(x => x.Kind is not null).ToDictionary(x => x.Name, x => x.Kind!, StringComparer.OrdinalIgnoreCase);
        var link = t.LinkColumn is null ? null : actual.TryGetValue(t.LinkColumn, out var l) ? l.Name : t.LinkColumn;
        return new Prepared(t, qualified, managed, isChild, spelled, text, notes) { Kinds = kinds, Link = link };
    }

    /// <summary>The value conversion a column type needs; null for text and other types (written as they are).</summary>
    internal static string? KindOf(string dbType)
    {
        var t = dbType.Trim().ToLowerInvariant();
        if (t is "bit" or "boolean" or "bool") return FieldFormatter.BooleanType;
        if (t is "int" or "integer" or "bigint" or "smallint" or "tinyint" or "int2" or "int4" or "int8") return FieldFormatter.IntegerType;
        if (t.StartsWith("numeric", StringComparison.Ordinal) || t.StartsWith("decimal", StringComparison.Ordinal) || t.StartsWith("float", StringComparison.Ordinal)
            || t is "money" or "smallmoney" or "real" or "double precision") return FieldFormatter.NumberType;
        if (t is "date" or "smalldatetime" || t.StartsWith("datetime", StringComparison.Ordinal) || t.StartsWith("timestamp", StringComparison.Ordinal)) return FieldFormatter.DateType;
        return null;
    }

    /// <summary>The columns of a managed or new table: a derived name that clashes with a chosen one or the link column is skipped.</summary>
    private static List<ColumnMapping> UniqueTargets(IReadOnlyList<ColumnMapping> columns, ColumnMapping? link)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (link is not null) used.Add(link.Target);
        var result = new List<ColumnMapping>();
        foreach (var c in columns.OrderByDescending(c => c.Explicit))
            if (used.Add(c.Target)) result.Add(c);
        // Keep the schema's field order.
        return columns.Where(result.Contains).ToList();
    }

    private static string DocIdType(string dbType) => IsPostgres(dbType) ? "varchar(64)" : "nvarchar(64)";

    /// <summary>
    /// Inserts the rows. Each value is converted for its column's type in the table (not only its field's schema type), so a number
    /// typed as text in the schema still goes into a numeric column. A value that cannot be read for a typed column ("—", "N/A" in a
    /// price) is left empty and listed in <paramref name="unreadable"/>, instead of failing the whole export.
    /// </summary>
    private static async Task InsertRowsAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, Prepared p, string? documentId, List<string> unreadable, CancellationToken ct)
    {
        var db = target.DbType;
        var names = new List<string>();
        if (p.Link is not null) names.Add(p.Link);
        names.AddRange(p.Columns.Select(c => c.Target));
        if (p.Managed)
        {
            names.Add(DocumentIdColumn);
            if (p.IsChild) names.Add(RowNumberColumn);
        }

        var sql = $"INSERT INTO {p.Qualified} ({string.Join(", ", names.Select(n => Quote(db, n)))}) VALUES ({string.Join(", ", names.Select((_, i) => $"@p{i}"))})";
        var rowNumber = 0;
        foreach (var row in p.Write.Rows)
        {
            rowNumber++;
            var values = new List<object?>();
            if (p.Link is not null) values.Add(Convert(p.Write.LinkValue, p.Link));
            foreach (var c in p.Columns)
            {
                row.TryGetValue(c.Source, out var value);
                values.Add(Convert(FieldFormatter.Apply(value, c.Format), c.Target));
            }

            if (p.Managed)
            {
                values.Add(documentId);
                if (p.IsChild) values.Add(rowNumber);
            }

            await ExecuteAsync(connection, tx, sql, cmd =>
            {
                for (var i = 0; i < values.Count; i++) AddParameter(cmd, $"p{i}", values[i] ?? DBNull.Value);
            }, ct);

            object? Convert(object? value, string column)
            {
                if (p.TextColumns.Contains(column)) return FieldFormatter.AsText(value);
                if (value is null || !p.Kinds.TryGetValue(column, out var kind)) return value;
                var converted = FieldFormatter.Apply(value, kind);
                if (converted is not string) return converted;
                var where = p.IsChild ? $"{p.Write.Table} row {rowNumber} {column}" : column;
                var shown = (string)converted;
                unreadable.Add($"{where} '{(shown.Length > 30 ? shown[..30] + "…" : shown)}'");
                return null;
            }
        }
    }

    // ---- table state ---------------------------------------------------------------------------------------------

    private static string Qualify(DatabaseTarget target, string table) => $"{Quote(target.DbType, target.Schema)}.{Quote(target.DbType, table)}";

    private static async Task<DatabaseTableInfo> InspectAsync(DbConnection connection, DbTransaction? tx, DatabaseTarget target, string table, CancellationToken ct)
    {
        var pg = IsPostgres(target.DbType);
        await using var command = connection.CreateCommand();
        command.Transaction = tx;
        AddParameter(command, "schema", target.Schema);
        AddParameter(command, "table", table);
        command.CommandText = pg
            ? """
              SELECT to_regclass(quote_ident(@schema) || '.' || quote_ident(@table)) IS NOT NULL,
                     COALESCE(obj_description(to_regclass(quote_ident(@schema) || '.' || quote_ident(@table)), 'pg_class'), '') LIKE '%BoldIdpManaged%'
              """
            : """
              SELECT CASE WHEN OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@table), 'U') IS NULL THEN 0 ELSE 1 END,
                     CASE WHEN EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 1 AND minor_id = 0 AND name = N'BoldIdpManaged'
                       AND major_id = OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@table), 'U')) THEN 1 ELSE 0 END
              """;
        bool exists, managed;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            exists = Convert.ToBoolean(reader.GetValue(0));
            managed = exists && Convert.ToBoolean(reader.GetValue(1));
        }

        if (!exists) return new DatabaseTableInfo(table, false, false, []);

        await using var q = connection.CreateCommand();
        q.Transaction = tx;
        AddParameter(q, "schema", target.Schema);
        AddParameter(q, "table", table);
        q.CommandText = pg
            ? """
              SELECT a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull, a.atthasdef,
                     (a.attidentity <> '' OR a.attgenerated <> ''),
                     EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid = a.attrelid AND i.indisprimary AND a.attnum = ANY (i.indkey))
              FROM pg_attribute a
              WHERE a.attrelid = to_regclass(quote_ident(@schema) || '.' || quote_ident(@table)) AND a.attnum > 0 AND NOT a.attisdropped
              ORDER BY a.attnum
              """
            : """
              SELECT c.name, t.name, c.is_nullable, CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END,
                     CASE WHEN c.is_identity = 1 OR c.is_computed = 1 OR t.name IN ('timestamp', 'rowversion') THEN 1 ELSE 0 END,
                     CASE WHEN EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                       WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id) THEN 1 ELSE 0 END
              FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
              WHERE c.object_id = OBJECT_ID(QUOTENAME(@schema) + '.' + QUOTENAME(@table), 'U')
              ORDER BY c.column_id
              """;
        var columns = new List<DatabaseColumnInfo>();
        await using (var r = await q.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                columns.Add(new DatabaseColumnInfo(r.GetString(0), r.GetString(1), Convert.ToBoolean(r.GetValue(5)), Convert.ToBoolean(r.GetValue(2)), Convert.ToBoolean(r.GetValue(3)), Convert.ToBoolean(r.GetValue(4))));
        }

        return new DatabaseTableInfo(table, true, managed, columns);
    }

    private static async Task MarkManagedAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, string table, CancellationToken ct)
    {
        if (!IsPostgres(target.DbType))
        {
            await ExecuteAsync(connection, tx, """
                EXEC sys.sp_addextendedproperty @name = N'BoldIdpManaged', @value = N'Created or managed by Bold IDP',
                  @level0type = N'SCHEMA', @level0name = @schema, @level1type = N'TABLE', @level1name = @table
                """, cmd => { AddParameter(cmd, "schema", target.Schema); AddParameter(cmd, "table", table); }, ct);
            return;
        }

        // PostgreSQL: the tag is added to the table comment, keeping any comment the table already has. COMMENT takes a literal only.
        string existing;
        await using (var q = connection.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT COALESCE(obj_description(to_regclass(quote_ident(@schema) || '.' || quote_ident(@table)), 'pg_class'), '')";
            AddParameter(q, "schema", target.Schema);
            AddParameter(q, "table", table);
            existing = Convert.ToString(await q.ExecuteScalarAsync(ct)) ?? string.Empty;
        }

        var comment = (existing.Length > 0 ? existing + " " : string.Empty) + "[BoldIdpManaged] Created or managed by Bold IDP.";
        await ExecuteAsync(connection, tx, $"COMMENT ON TABLE {Qualify(target, table)} IS '{comment.Replace("'", "''")}'", null, ct);
    }

    // ---- plumbing ------------------------------------------------------------------------------------------------

    private static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction? tx, string sql, Action<DbCommand>? bind, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        bind?.Invoke(command);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static void RequireIdentifiers(DatabaseTarget target)
    {
        if (!IsValidIdentifier(target.Schema)) throw new ArgumentException("Schema name is not valid.");
        if (!IsValidIdentifier(target.Table)) throw new ArgumentException("Table name is not valid.");
    }

    private async Task<DbConnection> OpenAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct)
    {
        if (_connect is not null) return await _connect(target, ct);
        var password = target.IntegratedSecurity ? string.Empty : await _secrets.ResolveSecretAsync(tenantId, target.SecretReference, ct);
        DbConnection connection;
        if (IsPostgres(target.DbType))
        {
            var host = target.Server;
            var port = 5432;
            var idx = host.LastIndexOf(':');
            if (idx > 0 && int.TryParse(host[(idx + 1)..], out var parsed)) { port = parsed; host = host[..idx]; }
            connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = target.Database,
                Username = target.User,
                Password = password,
                Timeout = 10,
            }.ConnectionString);
        }
        else
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = target.Server,
                InitialCatalog = target.Database,
                ConnectTimeout = 10,
                Encrypt = true,
                TrustServerCertificate = target.TrustServerCertificate,
            };
            if (target.IntegratedSecurity)
            {
                builder.IntegratedSecurity = true;
            }
            else
            {
                builder.UserID = target.User;
                builder.Password = password;
            }

            connection = new SqlConnection(builder.ConnectionString);
        }

        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string Describe(Exception ex) => ex switch
    {
        InvalidOperationException { Message: var m } when m.Contains("environment variable", StringComparison.OrdinalIgnoreCase) => m,
        ArgumentException a => a.Message,
        SqlException sql => $"SQL Server error {sql.Number}: {sql.Message}",
        NpgsqlException pg => $"PostgreSQL error: {pg.Message}",
        _ => "The database connection or statement failed. Check the server, credentials and permissions.",
    };
}
