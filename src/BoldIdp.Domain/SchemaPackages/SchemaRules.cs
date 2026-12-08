using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BoldIdp.Domain.SchemaPackages;

[JsonConverter(typeof(JsonStringEnumConverter<SchemaRuleType>))]
public enum SchemaRuleType
{
    RequiredField = 0,
    DateValidation = 1,
    NumericValidation = 2,
    PatternValidation = 3,
    CrossFieldValidation = 4,
    CustomExpression = 5
}

[JsonConverter(typeof(JsonStringEnumConverter<SchemaRuleSeverity>))]
public enum SchemaRuleSeverity
{
    Error = 0,
    Warning = 1
}

/// <summary>One business rule of a schema (schema.json "rules"). The expression is evaluated by <see cref="SchemaRuleEvaluator"/>.</summary>
public sealed record SchemaRuleDefinition
{
    [JsonConstructor]
    public SchemaRuleDefinition(string id, SchemaRuleType type, SchemaRuleSeverity severity, string expression, string message)
    {
        // Content problems are reported by SchemaRuleChecks (HTTP 422), not thrown here, so a bad payload never surfaces as a 500.
        Id = id?.Trim() ?? string.Empty;
        Type = type;
        Severity = severity;
        Expression = expression?.Trim() ?? string.Empty;
        Message = message?.Trim() ?? string.Empty;
    }

    public string Id { get; }
    public SchemaRuleType Type { get; }
    public SchemaRuleSeverity Severity { get; }
    public string Expression { get; }
    public string Message { get; }
}

/// <summary>Outcome of executing rules (S-005R section 33).</summary>
public sealed record ValidationResult(bool IsValid, IList<string> Errors, IList<string> Warnings)
{
    public static ValidationResult From(IEnumerable<string> errors, IEnumerable<string> warnings)
    {
        var e = errors.ToList();
        return new ValidationResult(e.Count == 0, e, warnings.ToList());
    }
}

/// <summary>Static (definition-time) checks of schema rules. Never throws for invalid content.</summary>
public static class SchemaRuleChecks
{
    private static readonly Regex IdRegex = new("^[A-Za-z][A-Za-z0-9_-]{0,99}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    public const int MaxMessageLength = 500;
    public const int MaxExpressionLength = 500;

    public static IReadOnlyList<string> Check(SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var errors = new List<string>();
        var fieldNames = schema.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var g in schema.Rules.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Duplicate rule id: {g.Key}");

        foreach (var rule in schema.Rules)
        {
            if (!IdRegex.IsMatch(rule.Id)) errors.Add($"Rule id '{rule.Id}' is invalid.");
            if (!Enum.IsDefined(rule.Type)) errors.Add($"Rule '{rule.Id}' has an unsupported type.");
            if (!Enum.IsDefined(rule.Severity)) errors.Add($"Rule '{rule.Id}' has an unsupported severity.");
            if (rule.Message.Length == 0) errors.Add($"Rule '{rule.Id}' message is required.");
            if (rule.Expression.Length == 0) { errors.Add($"Rule '{rule.Id}' expression is required."); continue; }
            if (rule.Message.Length > MaxMessageLength) errors.Add($"Rule '{rule.Id}' message exceeds {MaxMessageLength} characters.");
            if (rule.Expression.Length > MaxExpressionLength)
            {
                errors.Add($"Rule '{rule.Id}' expression exceeds {MaxExpressionLength} characters.");
                continue;
            }

            if (!SchemaRuleExpression.TryParse(rule.Expression, out var expr, out var parseError))
            {
                errors.Add($"Rule '{rule.Id}' expression is invalid: {parseError}");
                continue;
            }

            foreach (var name in expr!.Identifiers.Where(n => !fieldNames.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase))
                errors.Add($"Rule '{rule.Id}' references unknown field '{name}'.");
        }

        return errors;
    }
}

/// <summary>Executes the rules of a schema against extracted field values. Stateless and thread-safe.</summary>
public static class SchemaRuleEvaluator
{
    /// <summary>
    /// A rule is violated when its expression evaluates to false. When an operand is missing and the expression cannot be decided
    /// (for example a comparison against an absent value) the rule is not applicable and does not fail; use "field != null" to require a value.
    /// </summary>
    public static ValidationResult Evaluate(SchemaDefinition schema, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);

        var lookup = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var warnings = new List<string>();
        foreach (var rule in schema.Rules)
        {
            if (!SchemaRuleExpression.TryParse(rule.Expression, out var expr, out _)) continue;
            if (!expr!.IsViolatedBy(lookup)) continue;
            (rule.Severity == SchemaRuleSeverity.Error ? errors : warnings).Add(rule.Message);
        }

        return ValidationResult.From(errors, warnings);
    }

    /// <summary>The rules whose expression is definitely false for the values, with the field names each expression reads (first one is the primary field).</summary>
    public static IReadOnlyList<SchemaRuleViolation> Violations(SchemaDefinition schema, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);

        var lookup = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
        var result = new List<SchemaRuleViolation>();
        foreach (var rule in schema.Rules)
        {
            if (!SchemaRuleExpression.TryParse(rule.Expression, out var expr, out _)) continue;
            if (expr!.IsViolatedBy(lookup)) result.Add(new SchemaRuleViolation(rule, expr.Identifiers.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
        }

        return result;
    }

    /// <summary>
    /// The rules that could not run because a field they read has no value and the expression cannot be decided without it
    /// (for example "TotalAmount &gt; 100" with no TotalAmount). The missing fields come first in <see cref="SchemaRuleViolation.Fields"/>, then the others.
    /// </summary>
    public static IReadOnlyList<SchemaRuleViolation> NotEvaluated(SchemaDefinition schema, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);

        var lookup = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
        var result = new List<SchemaRuleViolation>();
        foreach (var rule in schema.Rules)
        {
            if (!SchemaRuleExpression.TryParse(rule.Expression, out var expr, out _) || !expr!.IsUndecidedBy(lookup)) continue;
            var all = expr.Identifiers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = all.Where(n => !lookup.TryGetValue(n, out var v) || string.IsNullOrWhiteSpace(v)).ToList();
            if (missing.Count == 0) continue;
            result.Add(new SchemaRuleViolation(rule, missing.Concat(all.Except(missing, StringComparer.OrdinalIgnoreCase)).ToList()));
        }

        return result;
    }
}

/// <summary>A schema rule that failed, with the fields its expression reads.</summary>
public sealed record SchemaRuleViolation(SchemaRuleDefinition Rule, IReadOnlyList<string> Fields);

/// <summary>
/// Small expression language: field names, numbers, 'strings', null, + - * /, == != &lt; &lt;= &gt; &gt;=, matches, &amp;&amp;, ||, parentheses.
/// Field names resolve case-insensitively; a missing or blank value is null.
/// </summary>
internal sealed class SchemaRuleExpression
{
    private static readonly object Unknown = new();
    private readonly Node _root;

    private SchemaRuleExpression(Node root, IReadOnlyList<string> identifiers) { _root = root; Identifiers = identifiers; }

    public IReadOnlyList<string> Identifiers { get; }

    /// <summary>Returns true when the expression is definitely false (rule violated), false when satisfied or undecidable.</summary>
    public bool IsViolatedBy(IReadOnlyDictionary<string, string?> values) => _root.Eval(values) is false;

    /// <summary>True when the expression is neither true nor false for the values (an operand is missing or unusable).</summary>
    public bool IsUndecidedBy(IReadOnlyDictionary<string, string?> values) => _root.Eval(values) is not bool;

    public static bool TryParse(string text, out SchemaRuleExpression? expression, out string error)
    {
        expression = null;
        try
        {
            var parser = new Parser(text);
            var root = parser.ParseAll();
            expression = new SchemaRuleExpression(root, parser.Identifiers);
            error = string.Empty;
            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---- AST ----------------------------------------------------------------------------------------------

    private abstract class Node { public abstract object? Eval(IReadOnlyDictionary<string, string?> v); }

    private sealed class Literal(object? value) : Node { public override object? Eval(IReadOnlyDictionary<string, string?> v) => value; }

    private sealed class Ident(string name) : Node
    {
        public override object? Eval(IReadOnlyDictionary<string, string?> v) =>
            v.TryGetValue(name, out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    private sealed class Neg(Node inner) : Node
    {
        public override object? Eval(IReadOnlyDictionary<string, string?> v) => TryNum(inner.Eval(v), out var n) ? -n : Unknown;
    }

    private sealed class Arith(char op, Node l, Node r) : Node
    {
        public override object? Eval(IReadOnlyDictionary<string, string?> v)
        {
            if (!TryNum(l.Eval(v), out var a) || !TryNum(r.Eval(v), out var b)) return Unknown;
            return op switch
            {
                '+' => a + b,
                '-' => a - b,
                '*' => a * b,
                _ => b == 0 ? Unknown : a / b
            };
        }
    }

    private sealed class Compare(string op, Node l, Node r) : Node
    {
        public override object? Eval(IReadOnlyDictionary<string, string?> v)
        {
            var a = l.Eval(v);
            var b = r.Eval(v);
            if (ReferenceEquals(a, Unknown) || ReferenceEquals(b, Unknown)) return Unknown;

            if (op == "matches")
            {
                if (a is null || b is null) return Unknown;
                try { return Regex.IsMatch(Convert.ToString(a, CultureInfo.InvariantCulture)!, Convert.ToString(b, CultureInfo.InvariantCulture)!, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException) { return Unknown; }
            }

            if (op is "==" or "!=")
            {
                bool eq;
                if (a is null || b is null) eq = a is null && b is null;
                else if (TryNum(a, out var x) && TryNum(b, out var y)) eq = x == y;
                else if (TryDate(a, out var d1) && TryDate(b, out var d2)) eq = d1 == d2;
                else eq = string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
                return op == "==" ? eq : !eq;
            }

            if (a is null || b is null) return Unknown;
            int cmp;
            if (TryNum(a, out var n1) && TryNum(b, out var n2)) cmp = n1.CompareTo(n2);
            else if (TryDate(a, out var t1) && TryDate(b, out var t2)) cmp = t1.CompareTo(t2);
            else return Unknown;
            return op switch { "<" => cmp < 0, "<=" => cmp <= 0, ">" => cmp > 0, _ => cmp >= 0 };
        }
    }

    private sealed class Logic(bool and, Node l, Node r) : Node
    {
        public override object? Eval(IReadOnlyDictionary<string, string?> v)
        {
            var a = l.Eval(v) as bool?;
            var b = r.Eval(v) as bool?;
            if (and)
            {
                if (a == false || b == false) return false;
                return a == true && b == true ? true : Unknown;
            }

            if (a == true || b == true) return true;
            return a == false && b == false ? false : Unknown;
        }
    }

    private static bool TryNum(object? o, out decimal n)
    {
        switch (o)
        {
            case decimal d: n = d; return true;
            case string s when decimal.TryParse(AmountText(s), NumberStyles.Number, CultureInfo.InvariantCulture, out n): return true;
            default: n = 0; return false;
        }
    }

    // Extracted amounts carry currency marks ("$12,600.00", "USD 12,600.00", "€12.600,00"); compare the number only.
    // "12.600,00" and "12,60" are read as decimal commas; "1,008" stays one thousand and eight.
    private static string AmountText(string s)
    {
        var t = Regex.Replace(s, @"[\p{Sc}\s]", string.Empty, RegexOptions.None, TimeSpan.FromMilliseconds(100));
        t = Regex.Replace(t, @"^[A-Za-z]{3}(?=[-\d.,])|(?<=[\d.,])[A-Za-z]{3}$", string.Empty, RegexOptions.None, TimeSpan.FromMilliseconds(100));
        if (Regex.IsMatch(t, @"^-?\d{1,3}(\.\d{3})+(,\d+)?$|^-?\d+,\d{1,2}$", RegexOptions.None, TimeSpan.FromMilliseconds(100)))
            t = t.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
        return t;
    }

    private static bool TryDate(object? o, out DateTimeOffset d)
    {
        if (o is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d)) return true;
        d = default;
        return false;
    }

    // ---- Parser -------------------------------------------------------------------------------------------

    private sealed class Parser
    {
        private readonly List<(string Kind, string Text)> _tokens = [];
        private int _pos;
        private readonly List<string> _identifiers = [];

        public Parser(string text) => Tokenize(text);

        public IReadOnlyList<string> Identifiers => _identifiers;

        public Node ParseAll()
        {
            var node = ParseOr();
            if (_pos < _tokens.Count) throw new FormatException($"Unexpected '{_tokens[_pos].Text}'.");
            return node;
        }

        private void Tokenize(string s)
        {
            var i = 0;
            while (i < s.Length)
            {
                var c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    var start = i;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    _tokens.Add(("num", s[start..i]));
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    var start = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    _tokens.Add(("id", s[start..i]));
                }
                else if (c is '\'' or '"')
                {
                    var end = s.IndexOf(c, i + 1);
                    if (end < 0) throw new FormatException("Unterminated string literal.");
                    _tokens.Add(("str", s[(i + 1)..end]));
                    i = end + 1;
                }
                else
                {
                    var two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                    if (two is "==" or "!=" or "<=" or ">=" or "&&" or "||") { _tokens.Add(("op", two)); i += 2; }
                    else if ("<>+-*/()".Contains(c)) { _tokens.Add(("op", c.ToString())); i++; }
                    else throw new FormatException($"Unexpected character '{c}'.");
                }
            }

            if (_tokens.Count == 0) throw new FormatException("Expression is empty.");
        }

        private bool Peek(string text) => _pos < _tokens.Count && _tokens[_pos].Text == text && _tokens[_pos].Kind is "op" or "id" && _tokens[_pos].Kind != "str";

        private Node ParseOr()
        {
            var left = ParseAnd();
            while (Peek("||")) { _pos++; left = new Logic(false, left, ParseAnd()); }
            return left;
        }

        private Node ParseAnd()
        {
            var left = ParseCompare();
            while (Peek("&&")) { _pos++; left = new Logic(true, left, ParseCompare()); }
            return left;
        }

        private Node ParseCompare()
        {
            var left = ParseAdd();
            if (_pos < _tokens.Count)
            {
                var t = _tokens[_pos];
                if ((t.Kind == "op" && t.Text is "==" or "!=" or "<" or "<=" or ">" or ">=")
                    || (t.Kind == "id" && t.Text.Equals("matches", StringComparison.OrdinalIgnoreCase)))
                {
                    _pos++;
                    var op = t.Kind == "id" ? "matches" : t.Text;
                    var right = ParseAdd();
                    if (op == "matches" && right is Literal { } lit && lit.Eval(new Dictionary<string, string?>()) is string pattern)
                    {
                        try { _ = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                        catch (ArgumentException) { throw new FormatException("Pattern is not a valid regular expression."); }
                    }

                    return new Compare(op, left, right);
                }
            }

            return left;
        }

        private Node ParseAdd()
        {
            var left = ParseMul();
            while (_pos < _tokens.Count && _tokens[_pos].Kind == "op" && _tokens[_pos].Text is "+" or "-")
            {
                var op = _tokens[_pos++].Text[0];
                left = new Arith(op, left, ParseMul());
            }

            return left;
        }

        private Node ParseMul()
        {
            var left = ParseUnary();
            while (_pos < _tokens.Count && _tokens[_pos].Kind == "op" && _tokens[_pos].Text is "*" or "/")
            {
                var op = _tokens[_pos++].Text[0];
                left = new Arith(op, left, ParseUnary());
            }

            return left;
        }

        private Node ParseUnary()
        {
            if (_pos < _tokens.Count && _tokens[_pos].Kind == "op" && _tokens[_pos].Text == "-") { _pos++; return new Neg(ParseUnary()); }
            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            if (_pos >= _tokens.Count) throw new FormatException("Unexpected end of expression.");
            var (kind, text) = _tokens[_pos++];
            switch (kind)
            {
                case "num": return new Literal(decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException($"Invalid number '{text}'."));
                case "str": return new Literal(text);
                case "id":
                    if (text.Equals("null", StringComparison.OrdinalIgnoreCase)) return new Literal(null);
                    if (text.Equals("matches", StringComparison.OrdinalIgnoreCase)) throw new FormatException("Unexpected 'matches'.");
                    _identifiers.Add(text);
                    return new Ident(text);
                case "op" when text == "(":
                    var inner = ParseOr();
                    if (_pos >= _tokens.Count || _tokens[_pos].Text != ")") throw new FormatException("Missing ')'.");
                    _pos++;
                    return inner;
                default:
                    throw new FormatException($"Unexpected '{text}'.");
            }
        }
    }
}
