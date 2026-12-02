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
/// Amt to Amount; Qty to Quantity; Dt to Date). A grid table's headers are compared only with the columns of the schema table that
/// best fits that grid; other labels only with fields outside tables. A label that matches several fields equally is left as it
/// was and reported; it is never guessed. The display name is a label for people and is not used. Pure.
/// </summary>
public static class SchemaFieldMatcher
{
    /// <summary>Default abbreviations, applied per word after lower-casing. "#" is its own word.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultAbbreviations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["no"] = "number", ["num"] = "number", ["nbr"] = "number", ["#"] = "number",
        ["amt"] = "amount", ["qty"] = "quantity", ["dt"] = "date",
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    /// <summary>One label to match. <c>TableId</c> groups the header cells of one grid table on the document; null outside tables.</summary>
    public sealed record Label(string Text, string? TableId);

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
                .Select(t => (t.Columns, Score: g.Select(l => l.Text).Distinct(StringComparer.OrdinalIgnoreCase).Count(h => Find(Key(h, abbr), t.Columns).Count == 1)))
                .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Columns).FirstOrDefault());

        var paths = new string?[labels.Count];
        var ambiguous = new List<string>();
        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var pool = label.TableId is null ? outside : tableFor.TryGetValue(label.TableId, out var cols) && cols is not null ? cols : null;
            if (pool is null) continue;
            var found = Find(Key(label.Text, abbr), pool);
            if (found.Count == 1) paths[i] = found[0].Path;
            else if (found.Count > 1) ambiguous.Add(label.Text);
        }

        return new Result(paths, ambiguous.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    // Field name first; descriptions only when no field name matches.
    private static List<Target> Find(string key, List<Target> pool)
    {
        if (key.Length == 0) return [];
        var byName = pool.Where(t => t.Key == key).ToList();
        return byName.Count > 0 ? byName : pool.Where(t => t.DescriptionKeys.Contains(key)).ToList();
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

    /// <summary>Comparison key: words split at spaces, punctuation and camelCase, lower-cased, abbreviations expanded, joined.</summary>
    public static string Key(string text, IReadOnlyDictionary<string, string>? abbreviations = null)
    {
        var abbr = abbreviations ?? DefaultAbbreviations;
        var spaced = Regex.Replace(text ?? string.Empty, "(?<=[a-z0-9])(?=[A-Z])", " ", RegexOptions.None, Timeout).Replace("#", " # ");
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
        var result = Match(fields.Select(f => new Label(f.Name, f.TableId)).ToList(), schema, abbreviations);
        for (var i = 0; i < fields.Count; i++)
        {
            if (result.Paths[i] is not { } path) continue;
            fields[i].SourceLabel ??= fields[i].Name;
            fields[i].Name = path;
        }

        return result.Ambiguous;
    }
}
