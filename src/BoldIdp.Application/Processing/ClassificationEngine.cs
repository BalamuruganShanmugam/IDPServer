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
/// Score (ST-SCHSEL) = half the share of the package's fields that were found + half the weight of its strongest matched keyword. It is the
/// confidence, the highest one wins, and neither built-in nor user packages have priority. When the lead over the next package is below
/// <see cref="CloseMargin"/> the result says that a person must look at it.
/// A package recognises a document when its evidence (field share + 0.5 per matched keyword) reaches the effective threshold =
/// max(package threshold, <see cref="ClassificationOptions.MinConfidence"/>) (D6, D7). A recognised document whose score is below that
/// threshold keeps its schema but needs review.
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
        var scored = new List<Scored>();

        foreach (var package in _source.GetAll().Where(p => p.Enabled))
        {
            var rawType = package.DocumentType?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(rawType) || string.Equals(rawType, VocabularyNormalizer.Unknown, StringComparison.OrdinalIgnoreCase))
                continue;

            var normalized = VocabularyNormalizer.Normalize(rawType);
            var type = normalized == VocabularyNormalizer.Unknown ? rawType : normalized;

            var (score, evidence) = Score(package, haystack, present);
            var threshold = ClassifierDefinitionChecks.EffectiveThreshold(package.Classifier.Threshold, _options.MinConfidence);
            if (score > 0) scored.Add(new Scored(type, package.SchemaName, package.SchemaSource == SchemaSource.System, score, threshold, evidence >= threshold - 1e-9, package.Classifier.AutoAssignSchema));
        }

        // Only the score ranks. The names make equal scores stable.
        var ranked = scored.OrderByDescending(s => s.Score)
            .ThenBy(s => s.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Type, StringComparer.Ordinal)
            .ToList();
        var winner = ranked.FirstOrDefault(s => s.Recognised);

        if (winner is null)
        {
            return Build(VocabularyNormalizer.Unknown, FallbackSchema(), 0m, [VocabularyNormalizer.Unknown]);
        }

        SchemaReviewReason? review = null;
        var next = ranked.FirstOrDefault(s => s != winner);
        if (next is not null && winner.Score - next.Score < CloseMargin)
        {
            // A user schema that does not recognise the document is never chosen; a person then decides.
            var mixed = winner.BuiltIn != next.BuiltIn && (next.BuiltIn || next.Recognised);
            review = mixed ? SchemaReviewReason.CloseToBuiltIn : SchemaReviewReason.PersonPicks;
            if (mixed && winner.BuiltIn) winner = next;
        }
        else if ((double)winner.Score < winner.Threshold - 1e-9)
        {
            review = SchemaReviewReason.BelowThreshold;
        }

        // AutoAssignSchema off: the document type is still reported, but the schema is left to the fallback until a person assigns it.
        var result = Build(winner.Type, winner.AutoAssign ? winner.Schema : FallbackSchema(), winner.Score, ranked.Select(r => r.Type).Prepend(winner.Type).Distinct().ToArray());
        result.SchemaReview = review;
        result.SchemaCandidates = ranked.Take(MaxCandidates).Select(r => new SchemaCandidate(r.Schema, r.Type, r.BuiltIn, r.Score)).ToArray();
        return result;
    }

    /// <summary>A smaller lead than this over the next schema is a close result.</summary>
    public const decimal CloseMargin = 0.10m;

    private const int MaxCandidates = 5;

    private sealed record Scored(string Type, string Schema, bool BuiltIn, decimal Score, double Threshold, bool Recognised, bool AutoAssign);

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

    /// <summary>Weight of a keyword that has none.</summary>
    private const double DefaultKeywordWeight = 0.8;

    /// <summary>What each matched keyword adds to the evidence that a package recognises the document at all.</summary>
    private const double KeywordEvidence = 0.5;

    /// <summary>The package's score (four decimals), and its evidence for recognising the document.</summary>
    private static (decimal Score, double Evidence) Score(SchemaPackage package, string haystack, HashSet<string> presentFields)
    {
        var c = package.Classifier;
        // Field names come from the schema itself and from the ticked classification fields, so custom schema fields count like prebuilt ones.
        var fields = package.Schema.Fields.Select(f => FieldKey(f.Name))
            .Concat(c.ClassificationFields.Where(f => f.Enabled).Select(f => FieldKey(f.FieldName)))
            .Where(k => k.Length > 0).Distinct().ToList();
        var matched = c.Keywords.Select(k => (Term: Normalize(k.Term), Weight: Math.Clamp(k.Weight ?? DefaultKeywordWeight, 0.0, 1.0)))
            .Where(k => k.Term.Length > 0 && ContainsPhrase(haystack, k.Term)).ToList();

        var fieldScore = fields.Count == 0 ? 0.0 : (double)fields.Count(presentFields.Contains) / fields.Count;
        var strongest = matched.Count == 0 ? 0.0 : matched.Max(k => k.Weight);

        return ((decimal)Math.Round((0.5 * fieldScore) + (0.5 * strongest), 4),
            fieldScore + (matched.Select(k => k.Term).Distinct().Count() * KeywordEvidence));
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
