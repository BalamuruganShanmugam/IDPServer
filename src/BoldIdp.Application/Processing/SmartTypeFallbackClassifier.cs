using System.Text.RegularExpressions;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;

namespace BoldIdp.Application.Processing;

/// <summary>Detects a document type with the Syncfusion built-in detector. Returns the type name, or null for "Unknown".</summary>
public interface ISmartDocumentTypeDetector
{
    string? Detect(byte[] content);
}

/// <summary>
/// Fallback for documents the rule engine left Unknown. The Syncfusion detector returns only a type name (no confidence or
/// keyword options in the installed package), so the confidence is a fixed value. A result that is not a built-in type,
/// or has no matching enabled package, stays Unknown with the default "Document Classifier" schema.
/// </summary>
public sealed class SmartTypeFallbackClassifier
{
    public static readonly IReadOnlyList<string> BuiltInTypes =
        ["Invoice", "Receipt", "Contract", "LeaseAgreement", "InsuranceClaim", "IDDocument", "Form"];

    private const string ModelName = "Bold-IDP-SmartDataExtractor";
    private const string ModelVersion = "1.0";
    private const decimal DetectedConfidence = 0.5m;

    private readonly ISchemaPackageSource _source;
    private readonly ISmartDocumentTypeDetector _detector;
    private readonly TimeProvider _clock;

    public SmartTypeFallbackClassifier(ISchemaPackageSource source, ISmartDocumentTypeDetector detector, TimeProvider clock)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Returns a classification when the detector finds a built-in type that has an enabled package; otherwise null.</summary>
    public ClassificationResult? TryClassify(byte[] content)
    {
        var packages = _source.GetAll().Where(p => p.Enabled).ToList();
        var detected = _detector.Detect(content);
        if (string.IsNullOrWhiteSpace(detected)) return null;

        var builtInName = BuiltInTypes.FirstOrDefault(b => Key(b) == Key(detected));
        if (builtInName is null) return null;

        var matching = packages.Where(p => Key(p.DocumentType) == Key(builtInName)).ToList();
        var package = matching.Count > 1 ? _source.FindByDocumentType(matching[0].DocumentType) ?? matching[0] : matching.FirstOrDefault();
        if (package is null) return null;

        var type = VocabularyNormalizer.Normalize(package.DocumentType);
        if (type == VocabularyNormalizer.Unknown) return null;

        const decimal confidence = DetectedConfidence;
        var schema = package.Classifier.AutoAssignSchema
            ? package.SchemaName
            : _source.FindByDocumentType(VocabularyNormalizer.Unknown)?.SchemaName ?? "Document Classifier";
        return new ClassificationResult(Guid.Empty, type, confidence, ModelName, ModelVersion, "Classified", [type])
        {
            ClassificationConfidence = confidence,
            MatchedSchema = schema,
            ClassificationTimestamp = _clock.GetUtcNow(),
            ClassificationSource = ClassificationSource.Engine,
            // The detector gives only a type: with several schemas of it, or a threshold above the fixed confidence, a person must look (ST-SCHSEL).
            SchemaReview = matching.Count > 1
                ? matching.Select(p => p.SchemaSource == BoldIdp.Domain.SchemaPackages.SchemaSource.System).Distinct().Count() > 1 ? SchemaReviewReason.CloseToBuiltIn : SchemaReviewReason.PersonPicks
                : (decimal)package.Classifier.Threshold > confidence ? SchemaReviewReason.BelowThreshold : null,
            SchemaCandidates = matching.Count > 1
                ? matching.Select(p => new SchemaCandidate(p.SchemaName, type, p.SchemaSource == BoldIdp.Domain.SchemaPackages.SchemaSource.System, confidence)).ToArray()
                : []
        };
    }

    private static string Key(string? name) => Regex.Replace(name ?? string.Empty, @"[^\p{L}\p{N}]+", string.Empty).ToLowerInvariant();
}
