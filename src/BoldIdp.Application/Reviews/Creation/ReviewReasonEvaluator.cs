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
        var fields = e.Fields.Select(f => new DocumentExtractionField
        {
            Id = f.FieldId == Guid.Empty ? Guid.NewGuid() : f.FieldId,
            ExtractionId = e.ExtractionId,
            FieldName = f.FieldName,
            FieldValue = f.FieldValue ?? string.Empty,
            Confidence = (decimal)f.Confidence,
            PageNumber = f.PageNumber,
            Source = f.Source,
            ValidationStatus = f.ValidationStatus,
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

        if (e.ClassificationConfidence < thresholds.ClassificationThreshold)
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
            && f.Confidence < ThresholdFor(f, definitions, thresholds));
        var lowOverall = fields.Any(f => !string.IsNullOrEmpty(f.FieldValue)
                                         && ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) != FieldValidationStatus.Missing)
                         && ReviewSummaryCalculator.Calculate(fields).OverallConfidence < thresholds.OverallConfidenceThreshold;
        if (lowField || lowOverall)
        {
            reasons.Add(ReviewReason.LowConfidence);
        }

        if (e.ManualReviewRequired)
        {
            reasons.Add(ReviewReason.ManualReviewRequired);
        }

        return new ReviewCreationEvaluation(reasons, fields);
    }

    private static decimal ThresholdFor(DocumentExtractionField field, IReadOnlyCollection<FieldDefinition> definitions, ReviewThresholds thresholds)
    {
        var definition = definitions.FirstOrDefault(d => string.Equals(d.Name, field.FieldName, StringComparison.OrdinalIgnoreCase));
        return definition is { ConfidenceThreshold: > 0 } ? definition.ConfidenceThreshold : thresholds.FieldConfidenceThreshold;
    }
}
