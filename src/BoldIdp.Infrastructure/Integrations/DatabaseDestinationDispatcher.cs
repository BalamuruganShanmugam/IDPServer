namespace BoldIdp.Infrastructure.Integrations;

using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using Microsoft.Data.SqlClient;
using Npgsql;

public sealed class DatabaseDestinationDispatcher : IDatabaseDestinationDispatcher
{
    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex SqlType = new(@"^[A-Za-z]+(\(\s*(\d+|max)(\s*,\s*\d+)?\s*\))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ISecretResolver _secrets;

    public DatabaseDestinationDispatcher(ISecretResolver secrets) => _secrets = secrets;

    public static bool IsPostgres(string dbType) => dbType.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase);

    public static bool IsValidIdentifier(string name) => Identifier.IsMatch(name);

    public static bool IsValidSqlType(string type) => SqlType.IsMatch(type.Trim());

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
        RequireIdentifiers(target);
        await using var connection = await OpenAsync(tenantId, target, ct);
        await using var command = connection.CreateCommand();
        var pg = IsPostgres(target.DbType);
        var p = pg ? "@" : "@";
        command.CommandText = $@"SELECT c.COLUMN_NAME, c.DATA_TYPE,
  CASE WHEN EXISTS (SELECT 1 FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE k
    JOIN INFORMATION_SCHEMA.TABLE_CONSTRAINTS t ON t.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND t.TABLE_SCHEMA = k.TABLE_SCHEMA
    WHERE t.CONSTRAINT_TYPE = 'PRIMARY KEY' AND k.TABLE_SCHEMA = c.TABLE_SCHEMA AND k.TABLE_NAME = c.TABLE_NAME AND k.COLUMN_NAME = c.COLUMN_NAME) THEN 1 ELSE 0 END
FROM INFORMATION_SCHEMA.COLUMNS c WHERE c.TABLE_SCHEMA = {p}schema AND c.TABLE_NAME = {p}table ORDER BY c.ORDINAL_POSITION";
        AddParameter(command, "schema", target.Schema);
        AddParameter(command, "table", target.Table);

        var columns = new List<DatabaseColumn>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            columns.Add(new DatabaseColumn(reader.GetString(0), reader.GetString(1), Convert.ToInt32(reader.GetValue(2)) == 1));
        }

        return columns;
    }

    public async Task<DatabaseOperationResult> InsertAsync(Guid tenantId, DatabaseTarget target, IReadOnlyList<ColumnMapping> columns, IReadOnlyDictionary<string, object?> values, CancellationToken ct = default, bool addMissingColumns = false, IReadOnlyList<DatabaseChildTable>? children = null)
    {
        try
        {
            RequireIdentifiers(target);
            if (columns.Count == 0)
            {
                return new DatabaseOperationResult(false, "Map at least one column.");
            }

            var invalid = Validate(columns);
            if (invalid is not null) return new DatabaseOperationResult(false, invalid);
            children ??= Array.Empty<DatabaseChildTable>();
            foreach (var child in children)
            {
                if (!IsValidIdentifier(child.Table)) return new DatabaseOperationResult(false, $"'{child.Table}' is not a valid table name.");
                if (!IsValidIdentifier(child.LinkColumn)) return new DatabaseOperationResult(false, $"'{child.LinkColumn}' is not a valid column name.");
                invalid = Validate(child.Columns);
                if (invalid is not null) return new DatabaseOperationResult(false, invalid);
            }

            await using var connection = await OpenAsync(tenantId, target, ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            var table = $"{Quote(target.DbType, target.Schema)}.{Quote(target.DbType, target.Table)}";

            await Execute(connection, tx, BuildCreateTable(target, table, columns), null, ct);
            if (addMissingColumns) await AddMissingColumnsAsync(connection, tx, target, target.Table, columns, ct);
            var textColumns = await TextColumnsAsync(connection, tx, target, target.Table, ct);
            await InsertRowAsync(connection, tx, target, table, columns, values, null, ct, textColumns);

            var written = new List<string>();
            foreach (var child in children)
            {
                var childRows = 0;
                var childTarget = target with { Table = child.Table };
                var childName = $"{Quote(target.DbType, target.Schema)}.{Quote(target.DbType, child.Table)}";
                var linkType = IsPostgres(target.DbType) ? "varchar(200)" : "nvarchar(200)";
                var all = new List<ColumnMapping> { new(child.LinkColumn, child.LinkColumn, linkType, false) };
                all.AddRange(child.Columns);
                await Execute(connection, tx, BuildCreateTable(childTarget, childName, all), null, ct);
                if (addMissingColumns) await AddMissingColumnsAsync(connection, tx, target, child.Table, all, ct);
                var childText = await TextColumnsAsync(connection, tx, target, child.Table, ct);
                foreach (var row in child.Rows)
                {
                    await InsertRowAsync(connection, tx, target, childName, all, row, (child.LinkColumn, child.LinkValue), ct, childText);
                    childRows++;
                }

                written.Add($"{childRows} row(s) into {target.Schema}.{child.Table}");
            }

            await tx.CommitAsync(ct);
            return new DatabaseOperationResult(true, written.Count == 0
                ? $"Inserted 1 row into {target.Schema}.{target.Table}."
                : $"Inserted 1 row into {target.Schema}.{target.Table} and {string.Join(", ", written)}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DatabaseOperationResult(false, Describe(ex));
        }
    }

    private static string? Validate(IReadOnlyList<ColumnMapping> columns)
    {
        foreach (var c in columns)
        {
            if (!IsValidIdentifier(c.Target)) return $"'{c.Target}' is not a valid column name.";
            if (!IsValidSqlType(c.Type)) return $"'{c.Type}' is not a valid column type.";
        }

        return null;
    }

    private static async Task Execute(DbConnection connection, DbTransaction tx, string sql, Action<DbCommand>? bind, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The text columns of a table (char, varchar, text...). A number, date or yes/no value written into one of them is sent in its
    /// plain invariant form (2026-01-15), not the database's own conversion of a typed value.
    /// </summary>
    private static async Task<HashSet<string>> TextColumnsAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, string tableName, CancellationToken ct)
    {
        var text = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var q = connection.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT COLUMN_NAME, DATA_TYPE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table";
        AddParameter(q, "schema", target.Schema);
        AddParameter(q, "table", tableName);
        await using var r = await q.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var type = r.GetString(1);
            if (type.Contains("char", StringComparison.OrdinalIgnoreCase) || type.Contains("text", StringComparison.OrdinalIgnoreCase)) text.Add(r.GetString(0));
        }

        return text;
    }

    private static async Task InsertRowAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, string table, IReadOnlyList<ColumnMapping> columns, IReadOnlyDictionary<string, object?> values, (string Column, object? Value)? link, CancellationToken ct, IReadOnlySet<string>? textColumns = null)
    {
        var names = string.Join(", ", columns.Select(c => Quote(target.DbType, c.Target)));
        var parameters = string.Join(", ", columns.Select((_, i) => $"@p{i}"));
        await Execute(connection, tx, $"INSERT INTO {table} ({names}) VALUES ({parameters})", cmd =>
        {
            for (var i = 0; i < columns.Count; i++)
            {
                object? value;
                if (link is { } l && columns[i].Target == l.Column) value = l.Value;
                else
                {
                    values.TryGetValue(columns[i].Source, out value);
                    value = FieldFormatter.Apply(value, columns[i].Format);
                    if (textColumns is not null && textColumns.Contains(columns[i].Target)) value = FieldFormatter.AsText(value);
                }

                AddParameter(cmd, $"p{i}", value ?? DBNull.Value);
            }
        }, ct);
    }

    private async Task AddMissingColumnsAsync(DbConnection connection, DbTransaction tx, DatabaseTarget target, string tableName, IReadOnlyList<ColumnMapping> columns, CancellationToken ct)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var q = connection.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table";
            AddParameter(q, "schema", target.Schema);
            AddParameter(q, "table", tableName);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) existing.Add(r.GetString(0));
        }

        var qualified = $"{Quote(target.DbType, target.Schema)}.{Quote(target.DbType, tableName)}";
        foreach (var c in columns.Where(c => !existing.Contains(c.Target)))
        {
            var add = IsPostgres(target.DbType) ? "ADD COLUMN" : "ADD";
            await Execute(connection, tx, $"ALTER TABLE {qualified} {add} {Quote(target.DbType, c.Target)} {c.Type.Trim()} NULL", null, ct);
        }
    }

    private static string BuildCreateTable(DatabaseTarget target, string table, IReadOnlyList<ColumnMapping> columns)
    {
        var defs = string.Join(", ", columns.Select(c => $"{Quote(target.DbType, c.Target)} {c.Type.Trim()}{(c.IsPrimaryKey ? " NOT NULL" : string.Empty)}"));
        var pks = columns.Where(c => c.IsPrimaryKey).Select(c => Quote(target.DbType, c.Target)).ToList();
        var pk = pks.Count > 0 ? $", PRIMARY KEY ({string.Join(", ", pks)})" : string.Empty;
        var body = $"{defs}{pk}";
        return IsPostgres(target.DbType)
            ? $"CREATE TABLE IF NOT EXISTS {table} ({body})"
            : $"IF OBJECT_ID(N'{target.Schema}.{target.Table}', N'U') IS NULL CREATE TABLE {table} ({body})";
    }

    private static void RequireIdentifiers(DatabaseTarget target)
    {
        if (!IsValidIdentifier(target.Schema)) throw new ArgumentException("Schema name is not valid.");
        if (!IsValidIdentifier(target.Table)) throw new ArgumentException("Table name is not valid.");
    }

    private async Task<DbConnection> OpenAsync(Guid tenantId, DatabaseTarget target, CancellationToken ct)
    {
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
                Host = host, Port = port, Database = target.Database, Username = target.User, Password = password, Timeout = 10,
            }.ConnectionString);
        }
        else
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = target.Server, InitialCatalog = target.Database, ConnectTimeout = 10, Encrypt = true, TrustServerCertificate = target.TrustServerCertificate,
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
