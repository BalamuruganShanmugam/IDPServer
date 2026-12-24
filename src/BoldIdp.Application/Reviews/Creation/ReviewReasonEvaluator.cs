using BoldIdp.Contracts.Documents;
using System.Text.Json;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Creation;

public sealed record ReviewCreationEvaluation(IReadOnlyList<ReviewReason> Reasons, IReadOnlyList<DocumentExtractionField> Fields)
{
    public bool RequiresReview => Reasons.Count > 0;
}

/// <summary>Required-field adapter over the extraction schema (S-004R §1.5, §1.7). The review module never defines which fields are required.</summary>
public static class RequiredFieldResolver
{
    public static IReadOnlyList<FieldDefinition> RequiredFields(ExtractionSchema? schema) =>
        schema is null ? Array.Empty<FieldDefinition>() : schema.Fields.Where(f => f.Required).ToList();

    /// <summary>Creation-time unresolved test: null, empty or Missing (§1.5 outcomes).</summary>
    public static bool IsUnresolvedAtCreation(DocumentExtractionField? field) =>
        field is null
        || string.IsNullOrEmpty(field.FieldValue)
        || ReviewSummaryCalculator.ParseStatus(field.ValidationStatus) == FieldValidationStatus.Missing;
}

/// <summary>Evaluates the §1.4 reasons from the event, schema and tenant thresholds. Precedence is applied by <see cref="Review.Create"/>.</summary>
public static class ReviewReasonEvaluator
{
    /// <param name="package">
    /// The enabled package of the event's schema (FR-7D.4). When given, its required fields are matched by placement, not by name:
    /// an unresolved required field (table cells included) becomes Missing, and a required field with no extracted value is added
    /// as an empty Missing field under its schema name, which the reviewer then fills in.
    /// </param>
    public static ReviewCreationEvaluation Evaluate(ExtractionCompletedEvent e, ExtractionSchema? schema, ReviewThresholds thresholds,
        BoldIdp.Domain.SchemaPackages.SchemaPackage? package = null)
    {
        var fieldThresholds = package is null ? null : Flatten(package.Schema.Fields);
        var fields = e.Fields.Select(f => new DocumentExtractionField
        {
            Id = f.FieldId == Guid.Empty ? Guid.NewGuid() : f.FieldId,
            ExtractionId = e.ExtractionId,
            FieldName = f.FieldName,
            FieldValue = f.FieldValue ?? string.Empty,
            Confidence = (decimal)f.Confidence,
            PageNumber = f.PageNumber,
            Source = f.Source,
            ValidationStatus = ResolveValidationStatus(f, fieldThresholds),
            LocationMetadata = f.LocationMetadata is null ? null : JsonSerializer.Serialize(f.LocationMetadata),
            SourceLabel = f.SourceLabel
        }).ToList();

        var reasons = new List<ReviewReason>();
        var definitions = schema?.Fields ?? Array.Empty<FieldDefinition>();

        // §1.5: unresolved required fields become Missing; absent required fields are added as empty Missing fields.
        var missingRequired = false;
        foreach (var required in RequiredFieldResolver.RequiredFields(schema))
        {
            var field = fields.FirstOrDefault(f => string.Equals(f.FieldName, required.Name, StringComparison.OrdinalIgnoreCase));
            if (!RequiredFieldResolver.IsUnresolvedAtCreation(field))
            {
                continue;
            }

            missingRequired = true;
            if (field is null)
            {
                fields.Add(new DocumentExtractionField { ExtractionId = e.ExtractionId, FieldName = required.Name, ValidationStatus = nameof(FieldValidationStatus.Missing) });
            }
            else
            {
                field.ValidationStatus = nameof(FieldValidationStatus.Missing);
            }
        }

        if (package is not null)
        {
            var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(fields.Select(f => f.FieldName).ToList(), package.Schema);
            // REQ-1: a candidate that lost to a better value of the same single-value field is never required.
            var candidates = BoldIdp.Application.Reviews.Workspace.BestValue.LosingIds(fields, package.Schema);
            for (var i = 0; i < fields.Count; i++)
            {
                if (placements[i].Required && !candidates.Contains(fields[i].Id) && RequiredFieldResolver.IsUnresolvedAtCreation(fields[i]))
                {
                    missingRequired = true;
                    fields[i].ValidationStatus = nameof(FieldValidationStatus.Missing);
                }
            }

            var placed = placements.Where(p => p.SchemaPath is not null).Select(p => p.SchemaPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, _) in BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.RequiredWithoutRows(package.Schema).Where(r => !r.Paths.Any(placed.Contains)))
            {
                missingRequired = true;
                fields.Add(new DocumentExtractionField { ExtractionId = e.ExtractionId, FieldName = name, ValidationStatus = nameof(FieldValidationStatus.Missing) });
            }
        }

        if (package is not null && AddMissingRequiredCells(fields, package.Schema, e.ExtractionId))
        {
            missingRequired = true;
        }

        if (e.SchemaUncertain || e.ClassificationConfidence < thresholds.ClassificationThreshold)
        {
            reasons.Add(ReviewReason.ClassificationUncertain);
        }

        if (missingRequired)
        {
            reasons.Add(ReviewReason.MissingRequiredField);
        }

        if (e.ValidationErrors.Count > 0)
        {
            reasons.Add(ReviewReason.ValidationError);
        }

        var lowField = fields.Any(f =>
            ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) != FieldValidationStatus.Missing
            && !string.IsNullOrEmpty(f.FieldValue)
            && ConfidenceCalculator.Normalize(f.Confidence) < ThresholdFor(f, definitions, thresholds, fieldThresholds));
        var lowOverall = fields.Any(f => !string.IsNullOrEmpty(f.FieldValue)
                                         && ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) != FieldValidationStatus.Missing)
                         && ReviewSummaryCalculator.Calculate(fields).OverallConfidence < thresholds.OverallConfidenceThreshold;
        var lowTable = package is not null && HasLowTable(fields, package.Schema, thresholds.OverallConfidenceThreshold);
        if (lowField || lowOverall || lowTable)
        {
            reasons.Add(ReviewReason.LowConfidence);
        }

        if (e.ManualReviewRequired)
        {
            reasons.Add(ReviewReason.ManualReviewRequired);
        }

        return new ReviewCreationEvaluation(reasons, fields);
    }

    /// <summary>
    /// A required column that was not extracted for any row of a table that has rows gets one empty Missing cell per row, so the reviewer
    /// can type the value in the grid. An optional column nothing was matched to gets no cells: review does not show it.
    /// Rows are numbered by order within a column, so this is only done when the column has no cell at all (a gap in the middle of a column cannot be placed).
    /// </summary>
    private static bool AddMissingRequiredCells(List<DocumentExtractionField> fields, BoldIdp.Domain.SchemaPackages.SchemaDefinition schema, Guid extractionId)
    {
        var added = false;
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(fields.Select(f => f.FieldName).ToList(), schema);
        var rowsByTable = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var placedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in placements.Where(p => p.SchemaPath is not null && p.RowIndex is not null))
        {
            placedPaths.Add(p.SchemaPath!);
            var table = p.SchemaPath![..p.SchemaPath!.LastIndexOf('.')];
            rowsByTable[table] = Math.Max(rowsByTable.GetValueOrDefault(table), p.RowIndex!.Value);
        }

        void Walk(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> defs, string? parent)
        {
            foreach (var def in defs)
            {
                var path = parent is null ? def.Name : $"{parent}.{def.Name}";
                if (def.DataType == BoldIdp.Domain.SchemaPackages.FieldDataType.Table)
                {
                    if (!rowsByTable.TryGetValue(path, out var rows)) continue;
                    foreach (var column in def.Children.Where(c => c.Required && !placedPaths.Contains($"{path}.{c.Name}")))
                        for (var row = 0; row < rows; row++)
                        {
                            added = true;
                            fields.Add(new DocumentExtractionField
                            {
                                ExtractionId = extractionId,
                                FieldName = $"{path}.{column.Name}",
                                ValidationStatus = nameof(FieldValidationStatus.Missing),
                            });
                        }
                }
                else if (def.DataType == BoldIdp.Domain.SchemaPackages.FieldDataType.Object) Walk(def.Children, path);
            }
        }

        Walk(schema.Fields, null);
        return added;
    }

    /// <summary>A table is judged as one unit: its confidence (weakest row, see <see cref="TableConfidence"/>) below the overall threshold needs review.</summary>
    private static bool HasLowTable(IReadOnlyList<DocumentExtractionField> fields, BoldIdp.Domain.SchemaPackages.SchemaDefinition schema, decimal threshold)
    {
        var placements = BoldIdp.Application.Reviews.Workspace.ReviewFieldStructure.Place(fields.Select(f => f.FieldName).ToList(), schema);
        var cells = new Dictionary<(string Table, int Row), List<decimal>>();
        for (var i = 0; i < fields.Count; i++)
        {
            if (placements[i].SchemaPath is not { } path || placements[i].RowIndex is not { } row || string.IsNullOrEmpty(fields[i].FieldValue)
                || ReviewSummaryCalculator.ParseStatus(fields[i].ValidationStatus) == FieldValidationStatus.Missing) continue;
            var dot = path.LastIndexOf('.');
            if (dot < 0) continue;
            var key = (path[..dot], row);
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
            list.Add(fields[i].Confidence);
        }

        return cells.GroupBy(c => c.Key.Table).Any(g => TableConfidence.Table(g.Select(c => (IReadOnlyCollection<decimal>)c.Value)) < threshold);
    }

    /// <summary>One field threshold (0-1) shared with auto approval: the field's own value from the schema, else the default.</summary>
    private static decimal ThresholdFor(DocumentExtractionField field, IReadOnlyCollection<FieldDefinition> definitions, ReviewThresholds thresholds,
        Dictionary<string, int>? fieldThresholds)
    {
        if (fieldThresholds is not null && fieldThresholds.TryGetValue(field.FieldName, out var configured) && configured > 0)
            return configured / 100m;
        var definition = definitions.FirstOrDefault(d => string.Equals(d.Name, field.FieldName, StringComparison.OrdinalIgnoreCase));
        return definition is { ConfidenceThreshold: > 0 } ? ConfidenceCalculator.Normalize(definition.ConfidenceThreshold) : thresholds.FieldConfidenceThreshold;
    }

    private static Dictionary<string, int> Flatten(IReadOnlyList<BoldIdp.Domain.SchemaPackages.FieldDefinition> fields, string? parent = null)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            var path = parent is null ? f.Name : $"{parent}.{f.Name}";
            if (f.ConfidenceThreshold is { } ct) map[path] = ct;
            foreach (var kv in Flatten(f.Children, path)) map[kv.Key] = kv.Value;
        }
        return map;
    }

    private static string ResolveValidationStatus(ExtractedFieldDto f, Dictionary<string, int>? fieldThresholds)
    {
        // A person confirms every value from AI, however confident AI was.
        if (f.Source == Review.AiSource && !string.IsNullOrEmpty(f.FieldValue))
            return nameof(FieldValidationStatus.NeedsReview);
        if (fieldThresholds is null)
            return f.ValidationStatus;
        if (ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) is FieldValidationStatus.Modified or FieldValidationStatus.Missing)
            return f.ValidationStatus;
        var threshold = fieldThresholds.TryGetValue(f.FieldName, out var configured) && configured > 0 ? configured / 100m : AutoApprovalEvaluator.DefaultThreshold;
        return ConfidenceCalculator.Normalize((decimal)f.Confidence) >= threshold ? nameof(FieldValidationStatus.Validated) : nameof(FieldValidationStatus.NeedsReview);
    }
}
