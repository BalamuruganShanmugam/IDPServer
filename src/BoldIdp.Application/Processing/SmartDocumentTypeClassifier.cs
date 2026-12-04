using System.Text.RegularExpressions;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Processing;

/// <summary>A document type handed to the detector: its name and the keywords that identify it.</summary>
public sealed record DetectorTypeDefinition(string TypeName, IReadOnlyList<string> Keywords);

/// <summary>What the detector found. <see cref="DocumentType"/> is "Unknown" when nothing matched.</summary>
public sealed record DocumentTypeDetection(string DocumentType, double Confidence, IReadOnlyDictionary<string, double> Scores);

/// <summary>
/// Detects the document type from the original file. The implementation lives in Infrastructure (Syncfusion Smart Data Extractor);
/// the given types are added to, or merged into, the detector's built-in types for this call only.
/// </summary>
public interface IDocumentTypeDetector
{
    DocumentTypeDetection Detect(Stream document, IReadOnlyList<DetectorTypeDefinition> types);
}

/// <summary>
/// First classification step: asks the detector (built-in types plus the keywords and classification fields of every enabled schema package).
/// Returns null when the detector found nothing usable, so the caller runs the text-based <see cref="IClassificationEngine"/> instead.
/// The types are rebuilt from the current packages on every call, so unchecking a field or removing a keyword applies to the next document.
/// </summary>
public sealed class SmartDocumentTypeClassifier
{
    private const string ModelName = "SmartDataExtractor";
    private const string ModelVersion = "1.0";

    // Bold IDP type names whose detector counterpart has a different name.
    private static readonly Dictionary<string, string> DetectorNames = new(StringComparer.OrdinalIgnoreCase) { ["ID Card"] = "IDDocument" };

    private readonly ISchemaPackageSource _source;
    private readonly IDocumentTypeDetector _detector;
    private readonly ClassificationOptions _options;
    private readonly TimeProvider _clock;

    public SmartDocumentTypeClassifier(ISchemaPackageSource source, IDocumentTypeDetector detector, IOptions<ClassificationOptions> options, TimeProvider clock)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public ClassificationResult? Classify(Stream document)
    {
        var packages = _source.GetAll().Where(p => p.Enabled).ToList();
        var definitions = BuildDefinitions(packages);
        var detection = _detector.Detect(document, definitions);

        if (string.IsNullOrWhiteSpace(detection.DocumentType)
            || string.Equals(detection.DocumentType, VocabularyNormalizer.Unknown, StringComparison.OrdinalIgnoreCase)
            || detection.Confidence < _options.MinConfidence - 1e-9)
            return null;

        var type = VocabularyNormalizer.NormalizeDetected(FromDetectorName(detection.DocumentType));
        if (type == VocabularyNormalizer.Unknown) return null;
        var fallback = _source.FindByDocumentType(VocabularyNormalizer.Unknown)?.SchemaName ?? "Document Classifier";
        string schema;

        var package = packages.FirstOrDefault(p => string.Equals(VocabularyNormalizer.Normalize(p.DocumentType), type, StringComparison.OrdinalIgnoreCase));
        if (package is not null)
            schema = package.Classifier.AutoAssignSchema ? package.SchemaName : fallback;
        else if (VocabularyNormalizer.Normalize(type) != VocabularyNormalizer.Unknown)
            return null; // A Bold IDP type with no enabled package: let the text engine decide.
        else
            schema = fallback; // A type only the detector knows (for example Contract): keep its name, use the fallback schema.

        var confidence = (decimal)Math.Round(Math.Min(1.0, Math.Max(0.0, detection.Confidence)), 4);
        var candidates = detection.Scores.Where(s => s.Value > 0).OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => VocabularyNormalizer.NormalizeDetected(FromDetectorName(s.Key))).Where(c => c != VocabularyNormalizer.Unknown).Prepend(type).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new ClassificationResult(Guid.Empty, type, confidence, ModelName, ModelVersion, "Classified", candidates)
        {
            ClassificationConfidence = confidence,
            MatchedSchema = schema,
            ClassificationTimestamp = _clock.GetUtcNow(),
            ClassificationSource = ClassificationSource.Engine
        };
    }

    private static List<DetectorTypeDefinition> BuildDefinitions(IEnumerable<BoldIdp.Domain.SchemaPackages.SchemaPackage> packages)
    {
        var byType = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            var type = VocabularyNormalizer.Normalize(package.DocumentType);
            if (type == VocabularyNormalizer.Unknown) continue;

            var keywords = package.Classifier.Keywords.Select(k => k.Term.Trim())
                .Concat(package.Classifier.ClassificationFields.Where(f => f.Enabled).Select(f => Humanize(f.FieldName)))
                .Where(k => k.Length > 0);

            if (!byType.TryGetValue(type, out var list)) byType[type] = list = [];
            foreach (var keyword in keywords)
                if (!list.Contains(keyword, StringComparer.OrdinalIgnoreCase)) list.Add(keyword);
        }

        return byType.Where(e => e.Value.Count > 0)
            .Select(e => new DetectorTypeDefinition(ToDetectorName(e.Key), e.Value))
            .OrderBy(d => d.TypeName, StringComparer.Ordinal)
            .ToList();
    }

    private static string ToDetectorName(string type) => DetectorNames.TryGetValue(type, out var name) ? name : type;

    private static string FromDetectorName(string name) =>
        DetectorNames.FirstOrDefault(e => string.Equals(e.Value, name, StringComparison.OrdinalIgnoreCase)).Key ?? name;

    // "invoiceNumber" and "invoice_number" become "invoice number", the way the words appear on the page.
    private static string Humanize(string fieldName) =>
        Regex.Replace(Regex.Replace(fieldName, "([a-z0-9])([A-Z])", "$1 $2"), @"[_\-\s]+", " ").Trim().ToLowerInvariant();
}
