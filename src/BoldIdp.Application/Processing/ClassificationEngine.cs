using System.Globalization;
using System.Text.RegularExpressions;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Processing;

/// <summary>
/// Platform-owned classification contract (FR-4A). Takes only the provider-independent extraction and returns the
/// extended <see cref="ClassificationResult"/>. A future AI engine implements this same contract and is chosen by composition.
/// </summary>
public interface IClassificationEngine
{
    ClassificationResult Classify(NormalizedExtractionResult? extraction);
}

/// <summary>
/// Deterministic, I/O-free rule engine. Rules come from each package's <see cref="ClassifierDefinition"/> via
/// <see cref="ISchemaPackageSource"/>; the engine holds no rule copy. It reads only the extraction (fields, tables,
/// entities, text), never file name, extension, MIME type or upload hint, and never calls an LLM (escalation settings are data).
/// Every package is scored: ticked fields share 1.0 equally (1.0 / ticked count each), and each matched keyword adds 0.5.
/// Packages are ranked on the uncapped score; the reported confidence is capped at 1.0. The score is the confidence, and the highest score at or above the threshold wins.
/// A package whose ticked classification fields were mostly found (at least half) ranks ahead of packages that matched on keywords alone:
/// fields are the specific evidence, while one or two common words ("total", "tax") are not. Built-in packages tick no fields, so among
/// them the ranking is unchanged.
/// Effective threshold = max(package threshold, <see cref="ClassificationOptions.MinConfidence"/>) (D6, D7).
/// </summary>
public sealed class RuleBasedClassificationEngine : IClassificationEngine
{
    private const string ModelName = "Bold-IDP-RuleBased";
    private const string ModelVersion = "1.0";

    private readonly ISchemaPackageSource _source;
    private readonly ClassificationOptions _options;
    private readonly TimeProvider _clock;

    public RuleBasedClassificationEngine(ISchemaPackageSource source, IOptions<ClassificationOptions> options, TimeProvider clock)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public ClassificationResult Classify(NormalizedExtractionResult? extraction)
    {
        var haystack = Normalize(BuildText(extraction));
        var present = PresentFieldKeys(extraction);
        var scored = new List<(string Type, string Schema, bool Custom, DateTimeOffset Updated, double Score, double Threshold, bool AutoAssign, bool FieldsMatched)>();

        foreach (var package in _source.GetAll().Where(p => p.Enabled))
        {
            var rawType = package.DocumentType?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(rawType) || string.Equals(rawType, VocabularyNormalizer.Unknown, StringComparison.OrdinalIgnoreCase))
                continue;

            var normalized = VocabularyNormalizer.Normalize(rawType);
            var type = normalized == VocabularyNormalizer.Unknown ? rawType : normalized;

            var (score, fieldScore) = Score(package, haystack, present);
            scored.Add((type, package.SchemaName, package.SchemaSource != SchemaSource.System, package.UpdatedDate, score, ClassifierDefinitionChecks.EffectiveThreshold(package.Classifier.Threshold, _options.MinConfidence), package.Classifier.AutoAssignSchema,
                fieldScore >= FieldsMatchedShare));
        }

        // Packages whose ticked fields were mostly found come first. Then rank on the uncapped score, so a package with more matches beats one
        // that merely reached 1.0. The type name only breaks exact ties.
        var ranked = scored.Where(s => s.Score > 0)
            .OrderByDescending(s => s.FieldsMatched)
            .ThenByDescending(s => s.Score)
            .ThenByDescending(s => s.Custom)
            .ThenByDescending(s => s.Updated)
            .ThenBy(s => s.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Type, StringComparer.Ordinal)
            .ToList();
        var winner = ranked.FirstOrDefault(s => s.Score >= s.Threshold - 1e-9);

        if (winner == default)
        {
            return Build(VocabularyNormalizer.Unknown, FallbackSchema(), 0m, [VocabularyNormalizer.Unknown]);
        }

        var candidates = ranked.Select(r => r.Type).Distinct().ToArray();
        // AutoAssignSchema off: the document type is still reported, but the schema is left to the fallback until a person assigns it.
        return Build(winner.Type, winner.AutoAssign ? winner.Schema : FallbackSchema(), (decimal)Math.Round(Math.Min(1.0, winner.Score), 4), candidates);
    }

    private string FallbackSchema() =>
        _source.FindByDocumentType(VocabularyNormalizer.Unknown)?.SchemaName ?? "Document Classifier";

    private ClassificationResult Build(string type, string schema, decimal confidence, IReadOnlyCollection<string> candidates) =>
        new(Guid.Empty, type, confidence, ModelName, ModelVersion, "Classified", candidates)
        {
            ClassificationConfidence = confidence,
            MatchedSchema = schema,
            ClassificationTimestamp = _clock.GetUtcNow(),
            ClassificationSource = ClassificationSource.Engine
        };

    private static string FieldKey(string? name) => Regex.Replace(name ?? string.Empty, @"[^\p{L}\p{N}]+", string.Empty).ToLowerInvariant();

    // Fields the provider extracted with a non-empty value, keyed without spaces or punctuation ("Invoice Number" and InvoiceNumber match).
    private static HashSet<string> PresentFieldKeys(NormalizedExtractionResult? e) =>
        e is null
            ? []
            : e.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => FieldKey(f.Name)).Where(k => k.Length > 0).ToHashSet();

    // Ticked fields share a total of 1.0 (e.g. 2 ticked fields = 0.5 each, 4 = 0.25 each). Each matched keyword adds 0.5.
    // The score is not capped here so packages that match more rank higher; only the reported confidence is capped at 1.0.
    private const double KeywordMatchScore = 0.5;

    /// <summary>Share of ticked fields that must be found for a package to rank ahead of keyword-only matches.</summary>
    private const double FieldsMatchedShare = 0.5;

    /// <summary>The package's score (fields plus keywords, uncapped) and the share of its ticked fields that were found.</summary>
    private static (double Score, double FieldScore) Score(SchemaPackage package, string haystack, HashSet<string> presentFields)
    {
        var c = package.Classifier;
        // Field names come from the schema itself and from the ticked classification fields, so custom schema fields count like prebuilt ones.
        var fields = package.Schema.Fields.Select(f => FieldKey(f.Name))
            .Concat(c.ClassificationFields.Where(f => f.Enabled).Select(f => FieldKey(f.FieldName)))
            .Where(k => k.Length > 0).Distinct().ToList();
        var keywords = c.Keywords.Select(k => Normalize(k.Term)).Where(k => k.Length > 0).Distinct().ToList();

        var fieldScore = fields.Count == 0 ? 0.0 : (double)fields.Count(presentFields.Contains) / fields.Count;
        var keywordScore = keywords.Count(k => ContainsPhrase(haystack, k)) * KeywordMatchScore;

        return (fieldScore + keywordScore, fieldScore);
    }

    private static string BuildText(NormalizedExtractionResult? e)
    {
        if (e is null) return string.Empty;
        var parts = new List<string> { e.Text };
        parts.AddRange(e.Fields.Select(f => f.Name));
        parts.AddRange(e.Fields.Select(f => f.Value));
        parts.AddRange(e.Tables.SelectMany(t => t.Rows).SelectMany(r => r.Cells).Select(c => c.Text));
        parts.AddRange(e.Entities.Select(x => x.Value));
        parts.AddRange(e.Objects.Select(o => o.Text));
        parts.AddRange(e.Barcodes.Select(b => b.Value));
        return string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static string Normalize(string? text) =>
        string.Join(' ', Regex.Replace((text ?? string.Empty).ToLower(CultureInfo.InvariantCulture), @"[^\p{L}\p{N}]+", " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool ContainsPhrase(string normalizedHaystack, string normalizedPhrase) =>
        normalizedPhrase.Length > 0 && (" " + normalizedHaystack + " ").Contains(" " + normalizedPhrase + " ", StringComparison.Ordinal);
}
