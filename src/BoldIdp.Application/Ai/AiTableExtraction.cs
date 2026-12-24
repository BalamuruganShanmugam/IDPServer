using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Ai;

/// <summary>One column of a schema table: its path inside the table (for example <c>Description</c>, or <c>Tax.Rate</c> inside a group).</summary>
public sealed record AiTableColumn(string Path, FieldDefinition Field);

/// <summary>
/// A schema table the rules left empty, or whose rows have missing or low-confidence cells. <see cref="ExistingRows"/> holds the rules'
/// rows in order (row 1 first), each keyed by column path.
/// </summary>
public sealed record AiTableTarget(
    string Path,
    FieldDefinition Table,
    IReadOnlyList<AiTableColumn> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, ExtractedField>> ExistingRows);

/// <summary>
/// Line items for LLM extraction (requirements FR-4): which tables to ask for, the request and JSON schema for them, how answers are read,
/// and the row check quantity × rate = amount (±1). Pure; <see cref="AiFieldExtractionService"/> grounds and saves the cells.
/// </summary>
public static class AiTableExtraction
{
    /// <summary>Rows read per table at most, so one answer stays a sensible size.</summary>
    public const int MaxRows = 200;

    private static readonly Regex RowMarks = new(@"\[\d+\]|\s*\(\d+\)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// Tables to ask for: a table with no rows from the rules (only when the document has a table, or the schema table is required), and a
    /// table whose rows have a cell that is missing or below its column's threshold. Tables inside tables are not asked for.
    /// </summary>
    public static IReadOnlyList<AiTableTarget> TablesNeedingAi(SchemaDefinition schema, IReadOnlyList<ExtractedField> fields, bool documentHasTables)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(fields);
        var withValue = fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();
        var placements = ReviewFieldStructure.Place(withValue.Select(f => f.Name).ToList(), schema);
        var targets = new List<AiTableTarget>();
        Walk(schema.Fields, null);
        return targets;

        void Walk(IReadOnlyList<FieldDefinition> definitions, string? parent)
        {
            foreach (var def in definitions)
            {
                var path = parent is null ? def.Name : $"{parent}.{def.Name}";
                if (def.DataType == FieldDataType.Object) { Walk(def.Children, path); continue; }
                if (def.DataType != FieldDataType.Table) continue;

                var columns = Columns(def.Children, null);
                if (columns.Count == 0) continue;
                var rows = new SortedDictionary<int, Dictionary<string, ExtractedField>>();
                for (var i = 0; i < withValue.Count; i++)
                {
                    var placed = placements[i];
                    if (placed.SchemaPath is null || placed.RowIndex is not { } row) continue;
                    if (!placed.SchemaPath.StartsWith(path + ".", StringComparison.OrdinalIgnoreCase)) continue;
                    var column = placed.SchemaPath[(path.Length + 1)..];
                    if (!rows.TryGetValue(row, out var cells)) rows[row] = cells = new Dictionary<string, ExtractedField>(StringComparer.OrdinalIgnoreCase);
                    // The most confident value when a cell was stored twice.
                    if (!cells.TryGetValue(column, out var existing)
                        || ConfidenceCalculator.Normalize(withValue[i].Confidence) > ConfidenceCalculator.Normalize(existing.Confidence))
                    {
                        cells[column] = withValue[i];
                    }
                }

                var existingRows = rows.Values.Select(r => (IReadOnlyDictionary<string, ExtractedField>)r).ToList();
                var needed = existingRows.Count == 0
                    ? documentHasTables || def.Required
                    : existingRows.Any(r => columns.Any(c => NeedsCell(r, c)));
                if (needed) targets.Add(new AiTableTarget(path, def, columns, existingRows));
            }
        }
    }

    /// <summary>True when the cell is missing or below its column's threshold.</summary>
    public static bool NeedsCell(IReadOnlyDictionary<string, ExtractedField> row, AiTableColumn column) =>
        !row.TryGetValue(column.Path, out var cell) || ConfidenceCalculator.Normalize(cell.Confidence) < Threshold(column.Field);

    public static decimal Threshold(FieldDefinition field) =>
        field.ConfidenceThreshold is > 0 ? field.ConfidenceThreshold.Value / 100m : Reviews.Creation.AutoApprovalEvaluator.DefaultThreshold;

    private static List<AiTableColumn> Columns(IReadOnlyList<FieldDefinition> children, string? parent)
    {
        var columns = new List<AiTableColumn>();
        foreach (var child in children)
        {
            var path = parent is null ? child.Name : $"{parent}.{child.Name}";
            if (child.DataType == FieldDataType.Table) continue;
            if (child.DataType == FieldDataType.Object) columns.AddRange(Columns(child.Children, path));
            else columns.Add(new AiTableColumn(path, child));
        }

        return columns;
    }

    /// <summary>The text that describes the tables, appended to the field list: <c>t1</c>, <c>t2</c> ... with columns <c>c1</c>, <c>c2</c> ...</summary>
    public static void Describe(StringBuilder input, IReadOnlyList<AiTableTarget> tables, Func<FieldDefinition, string> typeWords)
    {
        if (tables.Count == 0) return;
        input.Append("\nTables to find. Return one entry per row of the table, in document order, with each value copied from its own cell only (never join the text of two cells; a column with no cell in a row is left empty); ")
            .Append("leave out header, subtotal and total rows. Return every row: when a cell is doubtful leave only that cell empty, never leave out the row:\n");
        for (var t = 0; t < tables.Count; t++)
        {
            var table = tables[t];
            input.Append('t').Append(t + 1).Append(": ").Append(table.Table.DisplayName).Append(" (table ").Append(table.Path).Append(")\n");
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var field = table.Columns[c].Field;
                var aliases = field.Hints.SelectMany(h => h.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
                input.Append("  c").Append(c + 1).Append(": ").Append(field.DisplayName).Append(" (").Append(typeWords(field));
                if (aliases.Count > 0) input.Append("; also written as: ").Append(string.Join(", ", aliases));
                input.Append(')');
                if (AiFieldRoles.ColumnHint(field) is { Length: > 0 } hint) input.Append(". ").Append(hint);
                input.Append('\n');
            }
        }
    }

    /// <summary>Writes <c>t1 .. tN</c> into the answer schema: <c>{ rows: [ { c1: { value, source }, ... } ] }</c>, strict.</summary>
    public static void WriteSchema(Utf8JsonWriter w, IReadOnlyList<AiTableTarget> tables)
    {
        for (var t = 0; t < tables.Count; t++)
        {
            w.WriteStartObject($"t{t + 1}");
            w.WriteString("type", "object");
            w.WriteStartObject("properties");
            w.WriteStartObject("rows");
            w.WriteString("type", "array");
            w.WriteStartObject("items");
            w.WriteString("type", "object");
            w.WriteStartObject("properties");
            for (var c = 1; c <= tables[t].Columns.Count; c++)
            {
                w.WritePropertyName($"c{c}");
                AiFieldExtractionService.WriteValueSchema(w);
            }

            w.WriteEndObject();
            w.WriteStartArray("required");
            for (var c = 1; c <= tables[t].Columns.Count; c++) w.WriteStringValue($"c{c}");
            w.WriteEndArray();
            w.WriteBoolean("additionalProperties", false);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartArray("required");
            w.WriteStringValue("rows");
            w.WriteEndArray();
            w.WriteBoolean("additionalProperties", false);
            w.WriteEndObject();
        }
    }

    /// <summary>
    /// The rows of <c>t1 .. tN</c>: per table, per row, the (value, source) of each column. A missing table is no rows; at most
    /// <see cref="MaxRows"/> rows are read. Null when the answer is not a JSON object.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(string? Value, string? Source)[]>>? ReadRows(string? json, IReadOnlyList<AiTableTarget> tables)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? string.Empty);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var result = new List<IReadOnlyList<(string?, string?)[]>>(tables.Count);
            for (var t = 0; t < tables.Count; t++)
            {
                var rows = new List<(string?, string?)[]>();
                if (doc.RootElement.TryGetProperty($"t{t + 1}", out var table) && table.ValueKind == JsonValueKind.Object
                    && table.TryGetProperty("rows", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray().Take(MaxRows))
                    {
                        var cells = new (string?, string?)[tables[t].Columns.Count];
                        for (var c = 0; c < cells.Length; c++)
                        {
                            cells[c] = item.ValueKind == JsonValueKind.Object && item.TryGetProperty($"c{c + 1}", out var cell) && cell.ValueKind == JsonValueKind.Object
                                ? (AiFieldExtractionService.Text(cell, "value"), AiFieldExtractionService.Text(cell, "source"))
                                : (null, null);
                        }

                        rows.Add(cells);
                    }
                }

                result.Add(rows);
            }

            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The column indexes of quantity, rate and amount, when the table has all three. Matched on name, display name and aliases.
    /// </summary>
    public static (int Quantity, int Rate, int Amount)? ArithmeticColumns(IReadOnlyList<AiTableColumn> columns)
    {
        int quantity = -1, rate = -1, amount = -1;
        for (var i = 0; i < columns.Count; i++)
        {
            var f = columns[i].Field;
            if (f.DataType is not (FieldDataType.Number or FieldDataType.Decimal or FieldDataType.Integer)) continue;
            var words = string.Join(' ', new[] { f.Name, f.DisplayName }.Concat(f.Hints)).ToLowerInvariant();
            if (quantity < 0 && (words.Contains("qty") || words.Contains("quantity"))) quantity = i;
            else if (rate < 0 && (words.Contains("rate") || words.Contains("price"))) rate = i;
            else if (amount < 0 && (words.Contains("amount") || words.Contains("total") || words.Contains("value"))) amount = i;
        }

        return quantity >= 0 && rate >= 0 && amount >= 0 ? (quantity, rate, amount) : null;
    }

    /// <summary>
    /// Repairs a row the LLM shifted by one column: the quantity cell holds "quantity rate" ("4 350.00"), the rate cell holds the amount and
    /// the amount cell is empty. The row is realigned only when quantity × rate equals that amount (±1); any other row is returned as it is.
    /// </summary>
    public static (string? Value, string? Source)[] Realign((string? Value, string? Source)[] row, (int Quantity, int Rate, int Amount) at)
    {
        var parts = (row[at.Quantity].Value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !string.IsNullOrWhiteSpace(row[at.Amount].Value) || string.IsNullOrWhiteSpace(row[at.Rate].Value)
            || RowMatches(parts[0], parts[1], row[at.Rate].Value) != true) return row;

        var fixedRow = ((string? Value, string? Source)[])row.Clone();
        fixedRow[at.Quantity] = (parts[0], row[at.Quantity].Source);
        fixedRow[at.Rate] = (parts[1], row[at.Quantity].Source);
        fixedRow[at.Amount] = row[at.Rate];
        return fixedRow;
    }

    /// <summary>False when quantity × rate differs from amount by more than 1; null when a value is missing or not a number.</summary>
    public static bool? RowMatches(string? quantity, string? rate, string? amount)
    {
        if (!ValidationRuleEngine.TryNumber(quantity ?? string.Empty, out var q)
            || !ValidationRuleEngine.TryNumber(rate ?? string.Empty, out var r)
            || !ValidationRuleEngine.TryNumber(amount ?? string.Empty, out var a)) return null;
        return Math.Abs(q * r - a) <= 1m;
    }

    /// <summary>A stored field name without row marks: <c>LineItems[2].Amount</c> and <c>Amount (2)</c> become <c>LineItems.Amount</c> and <c>Amount</c>.</summary>
    public static string WithoutRowMarks(string name) => RowMarks.Replace(name ?? string.Empty, string.Empty).Trim();
}
