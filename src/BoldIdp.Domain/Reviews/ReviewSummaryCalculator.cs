namespace BoldIdp.Domain.Reviews;

/// <summary>Computes the S-004R §5 summary over the effective field set.</summary>
public static class ReviewSummaryCalculator
{
    /// <summary>Maps a stored extraction validation status to the review field status; unknown legacy values map to NeedsReview.</summary>
    public static FieldValidationStatus ParseStatus(string? status) =>
        Enum.TryParse<FieldValidationStatus>(status, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : FieldValidationStatus.NeedsReview;

    /// <summary>Default field confidence (0-1) below which a field with a value counts as low confidence. Matches the tenant review default.</summary>
    public const decimal DefaultLowConfidenceThreshold = 0.80m;

    public static ReviewSummary Calculate(IReadOnlyCollection<DocumentExtractionField> effectiveFields, decimal lowConfidenceThreshold = DefaultLowConfidenceThreshold)
    {
        var lowConfidence = 0;
        int validated = 0, needsReview = 0, missing = 0, modified = 0, withValue = 0;
        var confidenceSum = 0m;

        foreach (var field in effectiveFields)
        {
            var status = ParseStatus(field.ValidationStatus);
            switch (status)
            {
                case FieldValidationStatus.Validated: validated++; break;
                case FieldValidationStatus.NeedsReview: needsReview++; break;
                case FieldValidationStatus.Missing: missing++; break;
                case FieldValidationStatus.Modified: modified++; break;
            }

            if (status != FieldValidationStatus.Missing && !string.IsNullOrEmpty(field.FieldValue) && ConfidenceCalculator.IsBusinessField(field.FieldName))
            {
                confidenceSum += ConfidenceCalculator.Normalize(field.Confidence);
                withValue++;
                if (ConfidenceCalculator.Normalize(field.Confidence) < lowConfidenceThreshold) lowConfidence++;
            }
        }

        var overall = withValue == 0 ? 0m : Math.Round(confidenceSum / withValue, 2, MidpointRounding.AwayFromZero);
        return new ReviewSummary(effectiveFields.Count, validated, needsReview, missing, modified, needsReview + missing, overall, lowConfidence);
    }
}
