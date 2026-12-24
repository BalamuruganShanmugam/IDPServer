using System.Text.RegularExpressions;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Creation;

public sealed record AutoApprovalResult(bool AutoApprove, IReadOnlyList<string> Reasons);

/// <summary>
/// Phase 1 auto approval (S-012). A document is approved when every mandatory field has a value and its confidence is at or above
/// the field's configured threshold (default 0.90), no rule of Error severity fails, and the schema does not require a manual review.
/// Warnings never stop it.
/// Table cells are not judged one by one, because a table has many rows and no single value; a column that should have values and is
/// empty in every row stops auto approval (see <see cref="EmptyColumns"/>).
/// <para>
/// A schema with no mandatory fields is judged on the fields it did find instead: at least one schema field must have a value, and every
/// field that has one must meet its threshold. Without this, a schema whose fields are all optional approved every document, even with no
/// values or very low confidence, and no review was ever created for it.
/// </para>
/// </summary>
public static class AutoApprovalEvaluator
{
    public const decimal DefaultThreshold = 0.85m;

    /// <summary>The reason given when a document is not auto approved because no schema recognised it.</summary>
    public const string UnclassifiedReason = "Document type is Unknown: no schema recognised the document";

    /// <summary>
    /// True when the document landed on the Document Classifier fallback: its classified type is Unknown (or missing), or the schema
    /// it was extracted with has the Unknown type. Such a document is never auto approved, however well its fields were extracted:
    /// the classifier never scores an Unknown package, so nothing confirmed what the document is, and a person must check it.
    /// </summary>
    public static bool IsUnclassified(string? classifiedType, string? schemaDocumentType) =>
        string.IsNullOrWhiteSpace(classifiedType)
        || string.Equals(classifiedType.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase)
        || string.Equals(schemaDocumentType?.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <see cref="Evaluate(SchemaDefinition?, IEnumerable{ValueTuple{string, string?, decimal}})"/> for a classified document: an
    /// unclassified one (see <see cref="IsUnclassified"/>) is refused before its fields are looked at.
    /// </summary>
    public static AutoApprovalResult Evaluate(string? classifiedType, SchemaPackage? package, IEnumerable<(string Name, string? Value, decimal Confidence)> fields) =>
        IsUnclassified(classifiedType, package?.DocumentType)
            ? new AutoApprovalResult(false, [UnclassifiedReason])
            : package is null ? Evaluate(package?.Schema, fields) : EvaluatePackage(package, fields.ToList());

    /// <summary>The reason given when the schema's settings ask for a manual review of every document.</summary>
    public const string ManualReviewReason = "The schema requires a manual review";

    private static AutoApprovalResult EvaluatePackage(SchemaPackage package, List<(string Name, string? Value, decimal Confidence)> fields)
    {
        var reasons = Evaluate(package.Schema, fields).Reasons.ToList();
        if (package.ReviewSettings.RequireManualReview) reasons.Add(ManualReviewReason);
        reasons.AddRange(EmptyColumns(package.Schema, fields).Select(path => $"{path}: empty in every row"));
        // The same check the review shows and approval enforces, so what a person may not approve is never approved automatically either.
        var inputs = fields.Select(f => new SchemaPackages.ValidationFieldInput(f.Name ?? string.Empty, f.Value, ConfidenceCalculator.Normalize(f.Confidence))).ToArray();
        reasons.AddRange(SchemaPackages.ValidationRuleEngine.Evaluate(package.ValidationRules, inputs, package.Schema)
            .Where(v => v.Severity == ValidationSeverity.Error)
            .Select(v => $"{v.FieldName}: {v.Message}"));
        var placements = Workspace.ReviewFieldStructure.Place(fields.Select(f => f.Name ?? string.Empty).ToList(), package.Schema);
        var losing = Workspace.BestValue.Losers(fields.Select(f => new Workspace.BestValue.Candidate(f.Value, f.Confidence, null)).ToList(), placements, package.Schema);
        reasons.AddRange(Workspace.ReviewNumberCheck.Problems(package.Schema, fields.Select(f => (f.Name ?? string.Empty, f.Value)).ToList())
            .Where(p => !losing.Contains(p.Index)).Select(p => p.Message));
        return new AutoApprovalResult(reasons.Count == 0, reasons);
    }

    /// <summary>
    /// The columns of a table with rows that should have values but have none in any row: a required column, and an optional one whose
    /// heading is in the document. The heading is there when its cells were read as empty, or when a field that fits nothing in the schema
    /// has the column's words in its name ("Amount balance" for Amount). An optional column the document does not have is fine.
    /// </summary>
    private static IEnumerable<string> EmptyColumns(SchemaDefinition schema, List<(string Name, string? Value, decimal Confidence)> fields)
    {
        var placements = Workspace.ReviewFieldStructure.Place(fields.Select(f => f.Name ?? string.Empty).ToList(), schema);
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unplaced = new List<string>();
        for (var i = 0; i < fields.Count; i++)
        {
            if (placements[i].SchemaPath is not { } path)
            {
                unplaced.Add($" {Words(fields[i].Name)} ");
                continue;
            }

            if (placements[i].RowIndex is null) continue;
            read.Add(path);
            if (!string.IsNullOrWhiteSpace(fields[i].Value)) filled.Add(path);
        }

        return Walk(schema.Fields, null).ToList();

        IEnumerable<string> Walk(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions, string? parent)
        {
            foreach (var def in definitions)
            {
                var path = parent is null ? def.Name : $"{parent}.{def.Name}";
                if (def.DataType == FieldDataType.Object)
                {
                    foreach (var inner in Walk(def.Children, path)) yield return inner;
                }

                if (def.DataType != FieldDataType.Table || !def.Children.Any(c => read.Contains($"{path}.{c.Name}"))) continue;
                foreach (var column in def.Children)
                {
                    var name = $"{path}.{column.Name}";
                    if (!filled.Contains(name) && (column.Required || read.Contains(name) || unplaced.Any(u => u.Contains($" {Words(column.Name)} ", StringComparison.Ordinal))))
                        yield return name;
                }
            }
        }

        // "UnitPrice", "unit_price" and "Unit Price" are the same words.
        static string Words(string? name) =>
            Regex.Replace(Regex.Replace(name ?? string.Empty, "(?<=[a-z0-9])(?=[A-Z])", " ", RegexOptions.CultureInvariant, WordsTimeout), "[^A-Za-z0-9]+", " ", RegexOptions.CultureInvariant, WordsTimeout)
                .Trim().ToLowerInvariant();
    }

    private static readonly TimeSpan WordsTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// <see cref="Evaluate(string?, SchemaPackage?, IEnumerable{ValueTuple{string, string?, decimal}})"/> for a classified document. A schema
    /// that was close to another one, scored below its threshold, or was picked by a person is never auto approved (ST-SCHSEL).
    /// </summary>
    public static AutoApprovalResult Evaluate(ClassificationResult? classification, SchemaPackage? package, IEnumerable<(string Name, string? Value, decimal Confidence)> fields) =>
        classification?.SchemaReview is { } reason
            ? new AutoApprovalResult(false, [$"Schema choice needs a person: {reason}"])
            : Evaluate(classification?.DocumentType, package, fields);

    /// <summary>The reason given when AI filled in a value: a person confirms every AI value, however confident AI was.</summary>
    public const string AiValueReason = "A value was filled in by AI and needs a person to confirm it";

    /// <summary>The check the pipeline uses: the fields as extracted, so a document with a value from AI always goes to review.</summary>
    public static AutoApprovalResult Evaluate(ClassificationResult? classification, SchemaPackage? package, IReadOnlyCollection<ExtractedField> fields)
    {
        var result = Evaluate(classification, package, fields.Select(f => (f.Name, (string?)f.Value, f.Confidence)));
        return fields.Any(f => f.Source == BoldIdp.Domain.Reviews.Review.AiSource && !string.IsNullOrEmpty(f.Value))
            ? new AutoApprovalResult(false, [.. result.Reasons, AiValueReason])
            : result;
    }

    public static AutoApprovalResult Evaluate(SchemaDefinition? schema, IEnumerable<(string Name, string? Value, decimal Confidence)> fields)
    {
        if (schema is null)
        {
            return new AutoApprovalResult(false, ["No schema to evaluate"]);
        }

        var byName = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value, confidence) in fields)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value)) continue;
            var normalized = ConfidenceCalculator.Normalize(confidence);
            if (!byName.TryGetValue(name, out var existing) || normalized > existing) byName[name] = normalized;
        }

        var reasons = new List<string>();
        if (!HasRequiredField(schema.Fields))
        {
            JudgeFoundFields(schema.Fields, null);
            return new AutoApprovalResult(reasons.Count == 0, reasons);
        }

        Walk(schema.Fields, null);
        return new AutoApprovalResult(reasons.Count == 0, reasons);

        void JudgeFoundFields(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions, string? parent)
        {
            var found = 0;
            Judge(definitions, parent);
            if (found == 0) reasons.Add("No mandatory fields, and no schema field has a value");

            void Judge(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> defs, string? prefix)
            {
                foreach (var def in defs)
                {
                    var path = prefix is null ? def.Name : $"{prefix}.{def.Name}";
                    if (def.DataType == FieldDataType.Table) continue;
                    if (def.DataType == FieldDataType.Object) { Judge(def.Children, path); continue; }
                    if (!byName.TryGetValue(path, out var confidence)) continue;

                    found++;
                    var threshold = def.ConfidenceThreshold is > 0 ? def.ConfidenceThreshold.Value / 100m : DefaultThreshold;
                    if (confidence < threshold) reasons.Add($"{path}: confidence {confidence:0.##} below {threshold:0.##}");
                }
            }
        }

        static bool HasRequiredField(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions) =>
            definitions.Any(d => d.DataType != FieldDataType.Table && (d.DataType == FieldDataType.Object ? HasRequiredField(d.Children) : d.Required));

        void Walk(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> definitions, string? parent)
        {
            foreach (var def in definitions)
            {
                var path = parent is null ? def.Name : $"{parent}.{def.Name}";
                if (def.DataType == FieldDataType.Table) continue;
                if (def.DataType == FieldDataType.Object) { Walk(def.Children, path); continue; }
                if (!def.Required) continue;

                if (!byName.TryGetValue(path, out var confidence))
                {
                    reasons.Add($"{path}: missing");
                    continue;
                }

                var threshold = def.ConfidenceThreshold is > 0 ? def.ConfidenceThreshold.Value / 100m : DefaultThreshold;
                if (confidence < threshold) reasons.Add($"{path}: confidence {confidence:0.##} below {threshold:0.##}");
            }
        }
    }
}
