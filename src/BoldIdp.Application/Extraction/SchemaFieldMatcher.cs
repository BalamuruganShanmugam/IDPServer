using System.Text.RegularExpressions;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// REQ-3 (FR-7D.8): after classification, each label found on the document is matched to a schema field, so a document that says
/// "Invoice No." or "Inv #" still fills <c>InvoiceNumber</c>. For each label, in this order:
/// <list type="number">
/// <item>the field name;</item>
/// <item>only if no field name matches, the field's description, split at commas, each part compared as a separate label.</item>
/// </list>
/// Labels and names are compared ignoring case, spaces and punctuation, with common abbreviations expanded (No, Num and # to Number;
/// Amt to Amount; Qty to Quantity; Dt to Date; Inv to Invoice; Ref to Reference; PO to Purchase Order; Addr to Address; Desc to Description; Tot to Total; Bal to Balance; Acct to Account; Ph to Phone). A grid table's headers are compared only with the columns of the schema table that
/// best fits that grid; other labels only with fields outside tables. A label that matches several fields equally is left as it
/// was and reported; it is never guessed. The display name is a label for people and is not used. Pure.
/// </summary>
public static class SchemaFieldMatcher
{
    /// <summary>Default abbreviations, applied per word after lower-casing. "#" is its own word.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultAbbreviations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["no"] = "number",
        ["num"] = "number",
        ["nbr"] = "number",
        ["#"] = "number",
        ["amt"] = "amount",
        ["qty"] = "quantity",
        ["dt"] = "date",
        ["inv"] = "invoice",
        ["ref"] = "reference",
        ["po"] = "purchaseorder",
        ["addr"] = "address",
        ["desc"] = "description",
        ["tot"] = "total",
        ["bal"] = "balance",
        ["acct"] = "account",
        ["ph"] = "phone",
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static readonly Regex Bracketed = new(@"\([^()]*\)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    /// <summary>One label to match. <c>TableId</c> groups the header cells of one grid table on the document; null outside tables.
    /// <c>Value</c> is the text read beside the label, when known.</summary>
    public sealed record Label(string Text, string? TableId, string? Value = null);

    /// <summary>The schema path for each label (null when nothing matches), and the labels left unmatched because they were ambiguous.</summary>
    public sealed record Result(IReadOnlyList<string?> Paths, IReadOnlyList<string> Ambiguous);

    private sealed record Target(string Path, string Key, IReadOnlyList<string> DescriptionKeys);

    public static Result Match(IReadOnlyList<Label> labels, SchemaDefinition schema, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(schema);
        var abbr = abbreviations ?? DefaultAbbreviations;
        var outside = new List<Target>();
        var tables = new List<(string Path, List<Target> Columns)>();
        Collect(schema.Fields, null, outside, tables, abbr);

        // Each grid on the document is matched to the schema table whose columns fit the most of its headers.
        var tableFor = labels.Where(l => l.TableId is not null).GroupBy(l => l.TableId!)
            .ToDictionary(g => g.Key, g => tables
                .Select(t => (t.Columns, Score: g.Select(l => l.Text).Distinct(StringComparer.OrdinalIgnoreCase).Count(h => Find(Key(h, abbr), t.Columns, fuzzy: true).Count == 1)))
                .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Columns).FirstOrDefault());

        var paths = new string?[labels.Count];
        var ambiguous = new List<string>();
        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var pool = label.TableId is null ? outside : tableFor.TryGetValue(label.TableId, out var cols) && cols is not null ? cols : null;
            if (pool is null) continue;
            var found = Find(Key(label.Text, abbr), pool, fuzzy: label.TableId is not null);
            // A rate or unit in brackets is not part of the field's name: "Tax (8%)" is Tax, "Weight (kg)" is Weight. Tried only when the full
            // label matches nothing, so a schema field named with its brackets still wins.
            if (found.Count == 0 && Bracketed.IsMatch(label.Text))
            {
                found = Find(Key(Bracketed.Replace(label.Text, " "), abbr), pool, fuzzy: label.TableId is not null);
            }
            if (found.Count == 1) paths[i] = found[0].Path;
            else if (found.Count > 1) ambiguous.Add(label.Text);
        }

        // Documents often print only "Total" or "Subtotal" where the schema says TotalAmount or SubtotalAmount. Tried last, only outside tables,
        // and only for a field that no other label filled, so a label that names the field itself always wins. A value that is not one amount,
        // such as the subtotal and the tax read together ("4,690.00 844.20"), is left alone, so the AI step can still fill the field.
        var filled = paths.Where(p => p is not null).ToHashSet(StringComparer.Ordinal);
        var amounts = Enumerable.Range(0, labels.Count)
            .Where(i => paths[i] is null && labels[i].TableId is null && IsOneAmount(labels[i].Value))
            .Select(i => (Index: i, Key: Key(labels[i].Text, abbr)))
            .Where(x => x.Key.Length > 0)
            .Select(x => (x.Index, Found: outside.Where(t => t.Key == x.Key + "amount").ToList()))
            .Where(x => x.Found.Count == 1 && !filled.Contains(x.Found[0].Path))
            .GroupBy(x => x.Found[0].Path);
        foreach (var group in amounts.Where(g => g.Count() == 1))
        {
            paths[group.Single().Index] = group.Key;
        }

        return new Result(paths, ambiguous.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static bool IsOneAmount(string? value) =>
        value is null || Regex.Count(value, @"\d[\d.,']*", RegexOptions.CultureInvariant, Timeout) == 1;

    // Field name first; descriptions only when no field name matches.
    // For a table header only, a last step accepts a near miss ("Descriptin", "Unit Prce") when exactly one column is clearly the closest.
    private static List<Target> Find(string key, List<Target> pool, bool fuzzy = false)
    {
        if (key.Length == 0) return [];
        var byName = pool.Where(t => t.Key == key).ToList();
        if (byName.Count > 0) return byName;
        var byDescription = pool.Where(t => t.DescriptionKeys.Contains(key)).ToList();
        if (byDescription.Count > 0 || !fuzzy) return byDescription;
        var scored = pool.Select(t => (Target: t, Score: Similarity(key, t.Key))).Where(x => x.Score >= FuzzyThreshold).ToList();
        if (scored.Count == 0) return [];
        var best = scored.Max(x => x.Score);
        return scored.Where(x => x.Score == best).Select(x => x.Target).ToList();
    }

    private const double FuzzyThreshold = 0.8;

    /// <summary>1 minus the edit distance over the longer length; keys shorter than 4 characters never match loosely.</summary>
    internal static double Similarity(string a, string b)
    {
        if (a.Length < 4 || b.Length < 4) return a == b ? 1 : 0;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }

    private static void Collect(IReadOnlyList<FieldDefinition> fields, string? parent, List<Target> outside, List<(string, List<Target>)> tables, IReadOnlyDictionary<string, string> abbr)
    {
        foreach (var field in fields)
        {
            var path = parent is null ? field.Name : $"{parent}.{field.Name}";
            if (field.DataType == FieldDataType.Table)
                tables.Add((path, field.Children.Select(c => ToTarget($"{path}.{c.Name}", c, abbr)).ToList()));
            else if (field.DataType == FieldDataType.Object)
                Collect(field.Children, path, outside, tables, abbr);
            else
                outside.Add(ToTarget(path, field, abbr));
        }
    }

    private static Target ToTarget(string path, FieldDefinition field, IReadOnlyDictionary<string, string> abbr) =>
        new(path, Key(field.Name, abbr), field.Hints
            .SelectMany(h => h.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(part => Key(part, abbr)).Where(k => k.Length > 0).Distinct().ToList());

    /// <summary>Comparison key: words split at spaces, punctuation and camelCase ("PONumber" is PO Number), lower-cased, abbreviations expanded, joined.</summary>
    public static string Key(string text, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        var abbr = abbreviations ?? DefaultAbbreviations;
        // "P.O." is the abbreviation PO, not two words.
        var initials = Regex.Replace(text ?? string.Empty, @"\b(\p{L})\.(?=\p{L}\b)", "$1", RegexOptions.None, Timeout);
        var spaced = Regex.Replace(initials, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ", RegexOptions.None, Timeout).Replace("#", " # ");
        var words = Regex.Split(spaced, @"[^\p{L}\p{N}#]+", RegexOptions.None, Timeout)
            .Where(w => w.Length > 0)
            .Select(w => w.ToLowerInvariant())
            .Select(w => abbr.TryGetValue(w, out var full) ? full : w);
        return string.Concat(words);
    }

    /// <summary>
    /// Renames matched fields to their schema path in place, keeping the document's label as <see cref="ExtractedField.SourceLabel"/>.
    /// Returns the labels left unmatched because they were ambiguous, for logging.
    /// </summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<ExtractedField> fields, SchemaDefinition schema, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var result = Match(fields.Select(f => new Label(f.Name, f.TableId, f.Value ?? string.Empty)).ToList(), schema, abbreviations);
        var defined = new Dictionary<string, FieldDefinition>(StringComparer.Ordinal);
        Flatten(schema.Fields, null, defined);
        var abbr = abbreviations ?? DefaultAbbreviations;
        for (var i = 0; i < fields.Count; i++)
        {
            if (result.Paths[i] is not { } path) continue;
            var field = defined[path];
            // A matched field scores like one from a regular PDF: the rules' score, whatever the OCR per-word confidence was.
            fields[i].Confidence = Score(RulesEngineScore, MatchQuality(fields[i].Name, field, abbr));
            fields[i].ConfidenceSource = "engine x schema match";
            fields[i].SourceLabel ??= fields[i].Name;
            fields[i].Name = path;
        }

        return result.Ambiguous;
    }

    /// <summary>
    /// A two-column table the extractor read as label/value pairs is the rows of a schema table when its first row (its header) names two of that
    /// table's columns exactly, such as "Field | Value" for a table with columns Field and Value. The extractor gives no header marker, so the
    /// schema decides. The header pair is removed; every later pair becomes two fields, the label under the first column and the value under the
    /// second, in row order. A table whose first row matches no schema table is left as plain pairs. Returns how many rows were placed.
    /// </summary>
    public static int PlaceTableRows(List<ExtractedField> fields, SchemaDefinition schema, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(schema);
        var abbr = abbreviations ?? DefaultAbbreviations;
        var tables = new List<(string Path, List<Target> Columns)>();
        Collect(schema.Fields, null, [], tables, abbr);
        var placed = 0;
        foreach (var group in fields.Where(f => f.KeyValueTableId is not null).GroupBy(f => f.KeyValueTableId!).ToList())
        {
            var header = group.First();
            var labelKey = Key(header.Name, abbr);
            var valueKey = Key(header.Value, abbr);
            var columns = tables.Select(t => (Label: t.Columns.SingleOrDefault(c => c.Key == labelKey), Value: t.Columns.SingleOrDefault(c => c.Key == valueKey)))
                .FirstOrDefault(c => c.Label is not null && c.Value is not null && c.Label != c.Value);
            if (columns.Label is null || columns.Value is null)
            {
                continue;
            }

            fields.Remove(header);
            foreach (var pair in group.Skip(1))
            {
                var label = new ExtractedField
                {
                    Name = columns.Label.Path,
                    Value = pair.Name,
                    Confidence = pair.Confidence,
                    PageNumber = pair.PageNumber,
                    Source = pair.Source,
                    LocationMetadata = pair.LabelLocationMetadata ?? pair.LocationMetadata,
                    ConfidenceSource = pair.ConfidenceSource,
                    SourceLabel = header.Name,
                };
                fields.Insert(fields.IndexOf(pair), label);
                pair.SourceLabel = header.Value;
                pair.Name = columns.Value.Path;
                pair.LocationMetadata = pair.ValueLocationMetadata ?? pair.LocationMetadata;
                pair.KeyValueTableId = null;
                placed++;
            }
        }

        return placed;
    }

    private static readonly string[] GivenNameKeys = ["givennames", "givenname", "firstname", "firstnames", "forename", "forenames"];
    private static readonly string[] SurnameKeys = ["surname", "surnames", "lastname", "familyname"];

    /// <summary>
    /// Passports and ID cards print the surname and the given names apart, but the schema asks for one FullName. When the document gave no full
    /// name and exactly one value for each part, the parts are joined, given names first. Call after <see cref="Apply"/>. Returns true when added.
    /// </summary>
    public static bool JoinNameParts(List<ExtractedField> fields, SchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(schema);
        var target = schema.Fields.FirstOrDefault(f => f.DataType is not (FieldDataType.Table or FieldDataType.Object) && Key(f.Name) == "fullname");
        if (target is null || fields.Any(f => f.Name == target.Name && !string.IsNullOrWhiteSpace(f.Value))) return false;

        ExtractedField? Single(string[] keys)
        {
            var found = fields.Where(f => f.TableId is null && !string.IsNullOrWhiteSpace(f.Value) && keys.Contains(Key(f.Name))).ToList();
            return found.Select(f => f.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? found[0] : null;
        }

        if (Single(GivenNameKeys) is not { } given || Single(SurnameKeys) is not { } surname) return false;
        fields.RemoveAll(f => f.Name == target.Name);
        fields.Add(new ExtractedField
        {
            Name = target.Name,
            Value = $"{given.Value.Trim()} {surname.Value.Trim()}",
            Confidence = Score(RulesEngineScore, 0.90m),
            PageNumber = given.PageNumber,
            Source = given.Source,
            LocationMetadata = given.LocationMetadata,
            ConfidenceSource = "engine x schema match",
            SourceLabel = $"{given.SourceLabel ?? given.Name} + {surname.SourceLabel ?? surname.Name}",
        });
        return true;
    }

    private static readonly IReadOnlyDictionary<string, string> NoAbbreviations = new Dictionary<string, string>();

    private static string StripSpaces(string text) => string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    /// <summary>How closely the document's label is the schema field: its name ignoring spacing 1.00, ignoring case 0.95, with abbreviations 0.90;
    /// a keyword ignoring spacing 0.90, ignoring case 0.85, otherwise 0.80.</summary>
    public static decimal MatchQuality(string label, FieldDefinition field, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        var abbr = abbreviations ?? DefaultAbbreviations;
        var plain = Key(label, NoAbbreviations);
        var expanded = Key(label, abbr);
        if (StripSpaces(label) == StripSpaces(field.Name)) return 1.00m;
        if (plain == Key(field.Name, NoAbbreviations)) return 0.95m;
        if (expanded == Key(field.Name, abbr)) return 0.90m;
        var hints = field.Hints.SelectMany(h => h.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        if (hints.Any(h => StripSpaces(h) == StripSpaces(label))) return 0.90m;
        if (hints.Any(h => Key(h, NoAbbreviations) == plain)) return 0.85m;
        return 0.80m;
    }

    /// <summary>
    /// The engine reports little more than 0 or 0.9, so a matched field's confidence is the engine score (0.5 when it gave none)
    /// times how closely the label matched. The value's data type does not affect it.
    /// </summary>
    public const decimal RulesEngineScore = 1.0m;

    public static decimal Score(decimal engine, decimal matchQuality)
    {
        var score = (engine > 0m ? engine : 0.5m) * matchQuality;
        return Math.Round(Math.Clamp(score, 0m, 1m), 2);
    }

    private static void Flatten(IReadOnlyList<FieldDefinition> fields, string? parent, Dictionary<string, FieldDefinition> defined)
    {
        foreach (var field in fields)
        {
            var path = parent is null ? field.Name : $"{parent}.{field.Name}";
            defined[path] = field;
            Flatten(field.Children, path, defined);
        }
    }
}
