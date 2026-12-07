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
/// Score = capped sum of matched signal weights, so weak generic terms (tax, tin, return, total, account, statement)
/// are capped below the effective threshold and can never decide a type alone.
/// Effective threshold = max(package threshold, <see cref="ClassificationOptions.MinConfidence"/>) (D6, D7).
/// </summary>
public sealed class RuleBasedClassificationEngine : IClassificationEngine
{
    private const string ModelName = "Bold-IDP-RuleBased";
    private const string ModelVersion = "1.0";
    private const double DefaultSignalWeight = 0.5;
    private const double StrongSignalWeight = 0.8;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    // Generic terms that need supporting evidence (FR-7E).
    private static readonly HashSet<string> WeakTerms = new(["tax", "tin", "return", "total", "account", "statement"], StringComparer.OrdinalIgnoreCase);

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
        var scored = new List<(string Type, string Schema, double Score, double Threshold, bool AutoAssign)>();

        foreach (var package in _source.GetAll().Where(p => p.Enabled))
        {
            var type = VocabularyNormalizer.Normalize(package.DocumentType);
            if (type == VocabularyNormalizer.Unknown) continue;

            var score = Score(package.Classifier, haystack, present);
            scored.Add((type, package.SchemaName, score, ClassifierDefinitionChecks.EffectiveThreshold(package.Classifier.Threshold, _options.MinConfidence), package.Classifier.AutoAssignSchema));
        }

        // Stable order: score desc, then type name, so ties are deterministic regardless of source order.
        var ranked = scored.Where(s => s.Score > 0).OrderByDescending(s => s.Score).ThenBy(s => s.Type, StringComparer.Ordinal).ToList();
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

    private static double Score(ClassifierDefinition c, string haystack, HashSet<string> presentFields)
    {
        double strong = 0, weak = 0;

        // Enabled classification fields are signals when the field was actually extracted; High counts more than Low.
        foreach (var field in c.ClassificationFields)
            if (field.Enabled && presentFields.Contains(FieldKey(field.FieldName))) strong += field.Contribution;

        foreach (var k in c.Keywords)
        {
            if (!ContainsPhrase(haystack, Normalize(k.Term))) continue;
            var w = k.Weight ?? DefaultSignalWeight;
            if (WeakTerms.Contains(k.Term.Trim())) weak = Math.Max(weak, Math.Min(w, 0.3));
            else strong += w;
        }

        foreach (var phrase in c.ExamplePhrases)
            if (ContainsPhrase(haystack, Normalize(phrase))) strong += StrongSignalWeight;

        foreach (var pattern in c.RegexPatterns)
        {
            try
            {
                if (Regex.IsMatch(haystack, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)) strong += StrongSignalWeight;
            }
            catch (ArgumentException) { }
            catch (RegexMatchTimeoutException) { }
        }

        // Weak evidence only counts once at least one strong signal exists.
        return strong > 0 ? strong + weak : 0.0;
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
