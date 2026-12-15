using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.SchemaPackages;

/// <summary>One extracted field as the engine sees it. <see cref="Confidence"/> is on the internal 0-1 scale.</summary>
public sealed record ValidationFieldInput(string FieldName, string? Value, decimal Confidence);

/// <summary>
/// A failed rule. <see cref="Code"/> is the rule type (for example "pattern"), or "expression" for a schema rule. With a schema (FR-7D.6),
/// <see cref="SchemaPath"/> is the failing field's schema path and <see cref="RowIndex"/> its 1-based row in a table, list or
/// repeating group, so the review screen marks exactly that cell.
/// </summary>
public sealed record ValidationViolation(string FieldName, string RuleId, string Code, ValidationSeverity Severity, string Message, string? SchemaPath = null, int? RowIndex = null, IReadOnlyList<string>? RelatedFields = null);

/// <summary>
/// Runs stored <see cref="ValidationRuleDefinition"/> rules against extracted fields: required, pattern (regex), number
/// (min/max/range), date, length, list and minimum confidence. Pure: no I/O, no clock, no shared state.
/// Rules the engine does not execute (crossField and custom rules other than the number/confidence markers) are skipped.
/// </summary>
public static class ValidationRuleEngine
{
    /// <summary>Marker used by the client translation layer for an unbounded Number rule and for a confidence-only rule.</summary>
    public const string KindParameter = "kind";
    public const string NumberKind = "number";
    public const string ConfidenceKind = "confidence";

    /// <summary>
    /// Table-level rules are Custom rules whose field name is the table and whose "kind" is one of these. <c>minRows</c> and <c>maxRows</c> take "value";
    /// <c>rowFormula</c> takes "left" (column names), "operator" (+ - * /), "result" (a column name) and an optional "tolerance" (default 0.01): in every row, the left columns combined must equal the result.
    /// </summary>
    public const string MinRowsKind = "minRows";
    public const string MaxRowsKind = "maxRows";
    public const string RowFormulaKind = "rowFormula";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Rules against the schema, as ABBYY runs them (FR-7D.6): a rule names a schema field by path; a rule on a table column runs once per row; "required" on a column checks every existing row; "columnSum" compares a column's
    /// total with a single field. Fields are placed by <see cref="BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure"/>.
    /// A rule whose field is not in the schema is matched by extracted name, as without a schema.
    /// </summary>
    public static IReadOnlyList<ValidationViolation> Evaluate(IReadOnlyList<ValidationRuleDefinition> rules, IReadOnlyCollection<ValidationFieldInput> fields, SchemaDefinition? schema)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(fields);
        if (schema is null) return Evaluate(rules, fields);

        var inputs = fields.ToList();
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(inputs.Select(f => f.FieldName).ToList(), schema);
        // REQ-1: only the best value of a single-value field is checked; the other candidates play no part.
        var losers = BoldIdp.Application.Reviews.Workspace.BestValue.Losers(
            inputs.Select(f => new BoldIdp.Application.Reviews.Workspace.BestValue.Candidate(f.Value, f.Confidence, null)).ToList(), placements, schema);
        var byPath = new Dictionary<string, List<(ValidationFieldInput Input, int? Row)>>(StringComparer.Ordinal);
        for (var i = 0; i < inputs.Count; i++)
        {
            if (losers.Contains(i) || placements[i].SchemaPath is not { } path) continue;
            var key = Key(path);
            if (!byPath.TryGetValue(key, out var list)) byPath[key] = list = [];
            list.Add((inputs[i], placements[i].RowIndex));
        }

        var leaves = RepeatingByPath(schema);
        string? Resolve(string name) =>
            leaves.Keys.FirstOrDefault(p => Key(p) == Key(name))
            ?? leaves.Keys.FirstOrDefault(p => !p.Contains('.') && Key(p) == Key(name));

        var violations = new List<ValidationViolation>();
        var unmatched = new List<ValidationRuleDefinition>();
        var tables = TablesByPath(schema);
        AddRequiredTableViolations(tables, byPath, violations);
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            if (IsTableRule(rule) && tables.Keys.FirstOrDefault(t => Key(t) == Key(rule.FieldName)) is { } tablePath)
            {
                violations.AddRange(CheckTableRule(rule, tablePath, tables[tablePath], byPath));
                continue;
            }

            var path = Resolve(rule.FieldName);
            if (path is null)
            {
                unmatched.Add(rule);
                continue;
            }

            var entries = byPath.TryGetValue(Key(path), out var found) ? found.OrderBy(e => e.Row ?? 0).ToList() : [];
            if (rule.RuleType == ValidationRuleType.ColumnSum)
            {
                violations.AddRange(CheckColumnSum(rule, path, entries, byPath, Resolve));
            }
            else if (leaves[path])
            {
                // ABBYY: a rule on a column runs for each row that exists; an empty table has no rows to check.
                foreach (var (input, row) in entries) Check(rule, input, path, row, violations);
            }
            else
            {
                var first = entries.FirstOrDefault();
                Check(rule, first.Input, path, null, violations);
            }
        }

        if (unmatched.Count > 0) violations.AddRange(Evaluate(unmatched, fields));
        violations.AddRange(ExpressionViolations(schema, byPath));
        return violations;
    }

    private static bool IsTableRule(ValidationRuleDefinition rule) =>
        rule.RuleType == ValidationRuleType.Custom && TryString(rule.Parameters, KindParameter, out var kind) && kind is MinRowsKind or MaxRowsKind or RowFormulaKind;

    // Table path -> the table's column names.
    private static Dictionary<string, (bool Required, List<string> Columns)> TablesByPath(SchemaDefinition schema)
    {
        var result = new Dictionary<string, (bool, List<string>)>(StringComparer.OrdinalIgnoreCase);
        void Walk(IReadOnlyList<FieldDefinition> fields, string? parent)
        {
            foreach (var f in fields)
            {
                var path = parent is null ? f.Name : $"{parent}.{f.Name}";
                if (f.DataType == FieldDataType.Table) result[path] = (f.Required, f.Children.Select(c => c.Name).ToList());
                else if (f.DataType == FieldDataType.Object) Walk(f.Children, path);
            }
        }

        Walk(schema.Fields, null);
        return result;
    }

    // schema.json "rules": expressions over single-value fields (names as in the schema). A failed expression is one issue on its first field.
    private static IEnumerable<ValidationViolation> ExpressionViolations(SchemaDefinition schema, Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath)
    {
        if (schema.Rules.Count == 0) yield break;
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, list) in byPath)
        {
            var single = list.FirstOrDefault(e => e.Row is null);
            if (single.Input is not null) values[key] = single.Input.Value;
        }

        // byPath keys are normalised; expressions use schema names, so map each schema name to its normalised key.
        var named = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in schema.Fields) named[f.Name] = values.GetValueOrDefault(Key(f.Name));
        foreach (var v in SchemaRuleEvaluator.Violations(schema, named))
        {
            var primary = v.Fields.Count > 0 ? v.Fields[0] : v.Rule.Id;
            yield return new ValidationViolation(primary, v.Rule.Id, "expression", v.Rule.Severity == SchemaRuleSeverity.Error ? ValidationSeverity.Error : ValidationSeverity.Warning,
                v.Rule.Message, primary, null, v.Fields.Skip(1).ToList());
        }
    }

    /// <summary>
    /// Schema rule expressions that could not run because a field they read has no value. They are not failures: they never block approval or export.
    /// The primary field is the first missing one; <see cref="ValidationViolation.RelatedFields"/> lists every other field the rule reads.
    /// </summary>
    public static IReadOnlyList<ValidationViolation> NotEvaluated(IReadOnlyCollection<ValidationFieldInput> fields, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(schema);
        if (schema.Rules.Count == 0) return [];

        var inputs = fields.ToList();
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(inputs.Select(f => f.FieldName).ToList(), schema);
        var losers = BoldIdp.Application.Reviews.Workspace.BestValue.Losers(
            inputs.Select(f => new BoldIdp.Application.Reviews.Workspace.BestValue.Candidate(f.Value, f.Confidence, null)).ToList(), placements, schema);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < inputs.Count; i++)
        {
            if (losers.Contains(i) || placements[i].SchemaPath is not { } path || placements[i].RowIndex is not null) continue;
            values.TryAdd(Key(path), inputs[i].Value);
        }

        var named = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in schema.Fields) named[f.Name] = values.GetValueOrDefault(Key(f.Name));

        return SchemaRuleEvaluator.NotEvaluated(schema, named)
            .Select(v => new ValidationViolation(v.Fields[0], v.Rule.Id, "expression",
                v.Rule.Severity == SchemaRuleSeverity.Error ? ValidationSeverity.Error : ValidationSeverity.Warning,
                $"{v.Rule.Message} (not checked: {v.Fields[0]} was not found; enter a value to validate)", v.Fields[0], null, v.Fields.Skip(1).ToList()))
            .ToList();
    }


    // A row exists when any of its cells was extracted, even with an empty value.
    private static List<int> RowsOf(string tablePath, List<string> columns, Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath) =>
        columns.SelectMany(c => byPath.TryGetValue(Key($"{tablePath}.{c}"), out var cells) ? cells : [])
            .Where(c => c.Row is not null).Select(c => c.Row!.Value).Distinct().OrderBy(r => r).ToList();

    // A required table with no rows used to pass: there were no cells to be required.
    private static void AddRequiredTableViolations(Dictionary<string, (bool Required, List<string> Columns)> tables,
        Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath, List<ValidationViolation> into)
    {
        foreach (var (path, table) in tables)
        {
            if (table.Required && RowsOf(path, table.Columns, byPath).Count == 0)
                into.Add(new ValidationViolation(path, "table:required", "requiredTable", ValidationSeverity.Error, $"{path} is required but has no rows.", path));
        }
    }

    private static IEnumerable<ValidationViolation> CheckTableRule(ValidationRuleDefinition rule, string tablePath, (bool Required, List<string> Columns) table,
        Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath)
    {
        var rows = RowsOf(tablePath, table.Columns, byPath);
        TryString(rule.Parameters, KindParameter, out var kind);
        if (kind == MinRowsKind && TryDecimal(rule.Parameters, "value", out var min) && rows.Count < min)
            yield return Violation(rule, tablePath, "minRows", $"{tablePath} has {rows.Count} row(s); at least {min:0} required.") with { SchemaPath = tablePath };
        else if (kind == MaxRowsKind && TryDecimal(rule.Parameters, "value", out var max) && rows.Count > max)
            yield return Violation(rule, tablePath, "maxRows", $"{tablePath} has {rows.Count} row(s); at most {max:0} allowed.") with { SchemaPath = tablePath };
        else if (kind == RowFormulaKind)
        {
            foreach (var v in CheckRowFormula(rule, tablePath, table.Columns, rows, byPath)) yield return v;
        }
    }

    private static IEnumerable<ValidationViolation> CheckRowFormula(ValidationRuleDefinition rule, string tablePath, List<string> columns, List<int> rows,
        Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath)
    {
        var p = rule.Parameters;
        if (!p.TryGetValue("left", out var left) || left.ValueKind != JsonValueKind.Array || !TryString(p, "operator", out var op) || op.Length != 1 || "+-*/".IndexOf(op[0]) < 0
            || !TryString(p, "result", out var result))
            yield break;
        var leftNames = left.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        if (leftNames.Count < 2 || !columns.Contains(result, StringComparer.OrdinalIgnoreCase) || leftNames.Any(n => !columns.Contains(n, StringComparer.OrdinalIgnoreCase))) yield break;
        var tolerance = TryDecimal(p, "tolerance", out var t) ? t : 0.01m;

        ValidationFieldInput? Cell(string column, int row) =>
            byPath.TryGetValue(Key($"{tablePath}.{column}"), out var cells) ? cells.FirstOrDefault(c => c.Row == row).Input : null;

        foreach (var row in rows)
        {
            var operands = new List<decimal>();
            var readable = true;
            foreach (var name in leftNames)
            {
                var value = Cell(name, row)?.Value;
                if (value is null || !TryNumber(value, out var n)) { readable = false; break; }
                operands.Add(n);
            }

            var resultCell = Cell(result, row);
            if (!readable || resultCell?.Value is null || !TryNumber(resultCell.Value, out var expected)) continue;
            var calculated = operands[0];
            foreach (var n in operands.Skip(1))
            {
                if (op[0] == '/' && n == 0) { calculated = decimal.MaxValue; break; }
                calculated = op[0] switch { '+' => calculated + n, '-' => calculated - n, '*' => calculated * n, _ => calculated / n };
            }

            if (calculated == decimal.MaxValue || Math.Abs(calculated - expected) > tolerance)
                yield return Violation(rule, resultCell.FieldName, "rowFormula",
                    $"{tablePath} (row {row}): {string.Join($" {op} ", leftNames)} should equal {result}.") with
                { SchemaPath = $"{tablePath}.{columns.First(c => string.Equals(c, result, StringComparison.OrdinalIgnoreCase))}", RowIndex = row };
        }
    }

    // Leaf paths of the schema, true when the field repeats (a table column, a multiple-items field, a repeating-group member).
    private static Dictionary<string, bool> RepeatingByPath(SchemaDefinition schema)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Walk(IReadOnlyList<FieldDefinition> fields, string? parent)
        {
            foreach (var f in fields)
            {
                var path = parent is null ? f.Name : $"{parent}.{f.Name}";
                if (f.DataType == FieldDataType.Table) foreach (var c in f.Children) result[$"{path}.{c.Name}"] = true;
                else if (f.DataType == FieldDataType.Object) Walk(f.Children, path);
                else result[path] = false;
            }
        }

        Walk(schema.Fields, null);
        return result;
    }

    private static void Check(ValidationRuleDefinition rule, ValidationFieldInput? field, string path, int? row, List<ValidationViolation> into)
    {
        var name = field?.FieldName ?? rule.FieldName;
        var label = row is null ? path : $"{path} (row {row})";
        var value = field?.Value;
        if (rule.RuleType == ValidationRuleType.Required && string.IsNullOrWhiteSpace(value))
        {
            into.Add(Violation(rule, name, "required", $"{label} is required.") with { SchemaPath = path, RowIndex = row });
            return;
        }

        if (string.IsNullOrWhiteSpace(value) || field is null) return;
        var failure = CheckType(rule, value);
        if (failure is not null) into.Add(Violation(rule, name, failure.Value.Code, failure.Value.Message) with { SchemaPath = path, RowIndex = row });
    }

    // ABBYY column total: the column's numbers added up must equal the total field, within the tolerance.
    private static IEnumerable<ValidationViolation> CheckColumnSum(ValidationRuleDefinition rule, string columnPath, List<(ValidationFieldInput Input, int? Row)> cells,
        Dictionary<string, List<(ValidationFieldInput Input, int? Row)>> byPath, Func<string, string?> resolve)
    {
        if (!TryString(rule.Parameters, "totalField", out var totalName) || resolve(totalName) is not { } totalPath) yield break;
        var tolerance = TryDecimal(rule.Parameters, "tolerance", out var t) ? t : 0.01m;
        var sum = 0m;
        foreach (var (input, row) in cells)
        {
            if (string.IsNullOrWhiteSpace(input.Value)) continue;
            if (TryNumber(input.Value, out var n)) sum += n;
            else yield return Violation(rule, input.FieldName, "number", $"{columnPath} (row {row}) must be a number to be added up.") with { SchemaPath = columnPath, RowIndex = row };
        }

        var total = byPath.TryGetValue(Key(totalPath), out var totals) ? totals.FirstOrDefault().Input : null;
        var totalLabel = total?.FieldName ?? totalPath;
        if (total is null || string.IsNullOrWhiteSpace(total.Value) || !TryNumber(total.Value, out var expected))
        {
            yield return Violation(rule, totalLabel, "columnSum", $"{totalPath} must be a number to compare with the {columnPath} total of {sum}.") with { SchemaPath = totalPath };
            yield break;
        }

        if (Math.Abs(sum - expected) > tolerance)
            yield return Violation(rule, totalLabel, "columnSum", $"The {columnPath} column adds up to {sum}, but {totalPath} is {expected}.") with { SchemaPath = totalPath };
    }

    public static IReadOnlyList<ValidationViolation> Evaluate(IReadOnlyList<ValidationRuleDefinition> rules, IReadOnlyCollection<ValidationFieldInput> fields)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(fields);

        var byKey = new Dictionary<string, ValidationFieldInput>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var key = Key(field.FieldName);
            if (key.Length > 0) byKey.TryAdd(key, field);
        }

        var violations = new List<ValidationViolation>();
        foreach (var rule in rules.Where(r => r.Enabled))
        {
            byKey.TryGetValue(Key(rule.FieldName), out var field);
            var name = field?.FieldName ?? rule.FieldName;
            var value = field?.Value;
            var hasValue = !string.IsNullOrWhiteSpace(value);

            if (rule.RuleType == ValidationRuleType.Required && !hasValue)
            {
                violations.Add(Violation(rule, name, "required", $"{name} is required."));
                continue;
            }

            // Nothing to check on an absent value; "required" is the rule that reports absence.
            if (!hasValue || field is null) continue;

            var failure = CheckType(rule, value!);
            if (failure is not null) violations.Add(Violation(rule, name, failure.Value.Code, failure.Value.Message));
        }

        return violations;
    }

    private static (string Code, string Message)? CheckType(ValidationRuleDefinition rule, string value)
    {
        var p = rule.Parameters;
        var name = rule.FieldName;
        switch (rule.RuleType)
        {
            case ValidationRuleType.Pattern:
                if (!TryString(p, "pattern", out var pattern)) return null;
                try
                {
                    return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, RegexTimeout) ? null : ("pattern", $"{name} does not match the required pattern.");
                }
                catch (RegexMatchTimeoutException)
                {
                    return ("pattern", $"{name} could not be checked against the required pattern.");
                }

            case ValidationRuleType.MinLength:
                return TryDecimal(p, "value", out var minLength) && value.Length < minLength ? ("minLength", $"{name} must be at least {minLength:0} characters.") : null;

            case ValidationRuleType.MaxLength:
                return TryDecimal(p, "value", out var maxLength) && value.Length > maxLength ? ("maxLength", $"{name} must be at most {maxLength:0} characters.") : null;

            case ValidationRuleType.MinValue:
                if (!TryNumber(value, out var n1)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "value", out var minValue) && n1 < minValue ? ("minValue", $"{name} must be at least {minValue}.") : null;

            case ValidationRuleType.MaxValue:
                if (!TryNumber(value, out var n2)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "value", out var maxValue) && n2 > maxValue ? ("maxValue", $"{name} must be at most {maxValue}.") : null;

            case ValidationRuleType.Range:
                if (!TryNumber(value, out var n3)) return ("number", $"{name} must be a number.");
                return TryDecimal(p, "min", out var lo) && TryDecimal(p, "max", out var hi) && (n3 < lo || n3 > hi)
                    ? ("range", $"{name} must be between {lo} and {hi}.")
                    : null;

            case ValidationRuleType.Date:
                var format = TryString(p, "format", out var f) ? f : null;
                DateTime date;
                var ok = format is null
                    ? DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                    : DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
                if (!ok) return ("date", format is null ? $"{name} must be a valid date." : $"{name} must be a valid date in the format {format}.");
                var today = DateTime.UtcNow.Date;
                if (TryString(p, "mode", out var mode))
                {
                    if (mode.Equals("past", StringComparison.OrdinalIgnoreCase) && date.Date > today) return ("datePast", $"{name} must be today or earlier.");
                    if (mode.Equals("future", StringComparison.OrdinalIgnoreCase) && date.Date < today) return ("dateFuture", $"{name} must be today or later.");
                }

                return null;

            case ValidationRuleType.List:
                if (!p.TryGetValue("values", out var values) || values.ValueKind != JsonValueKind.Array) return null;
                var allowed = values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Trim());
                return allowed.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase) ? null : ("list", $"{name} must be one of the allowed values.");

            case ValidationRuleType.Custom:
                return TryString(p, KindParameter, out var kind) && kind == NumberKind && !TryNumber(value, out _)
                    ? ("number", $"{name} must be a number.")
                    : null;

            default:
                return null;
        }
    }

    private static ValidationViolation Violation(ValidationRuleDefinition rule, string fieldName, string code, string defaultMessage) =>
        new(fieldName, rule.Id, code, rule.Severity, string.IsNullOrWhiteSpace(rule.ErrorMessage) ? defaultMessage : rule.ErrorMessage!);

    // Names match regardless of spaces, case and punctuation ("Invoice Number" == InvoiceNumber), the same way classification matches fields.
    internal static string Key(string? name) => Regex.Replace(name ?? string.Empty, @"[^\p{L}\p{N}]+", string.Empty, RegexOptions.None, RegexTimeout).ToLowerInvariant();

    internal static bool TryNumber(string value, out decimal number) =>
        decimal.TryParse(Regex.Replace(value, @"[\p{Sc}\s]", string.Empty, RegexOptions.None, RegexTimeout), NumberStyles.Number, CultureInfo.InvariantCulture, out number);

    private static bool TryString(IReadOnlyDictionary<string, JsonElement> p, string key, out string value)
    {
        value = string.Empty;
        if (!p.TryGetValue(key, out var e) || e.ValueKind != JsonValueKind.String) return false;
        value = e.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryDecimal(IReadOnlyDictionary<string, JsonElement> p, string key, out decimal value)
    {
        value = 0;
        return p.TryGetValue(key, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out value);
    }
}
