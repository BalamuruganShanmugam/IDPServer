using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Exports;

/// <summary>A file produced by "Export Data".</summary>
public sealed record DocumentExportFile(string FileName, string ContentType, byte[] Content);

/// <summary>
/// "Export Data" on the document viewer: the document's data shaped like its schema (FR-7D.5), as JSON, XML, CSV or Excel.
/// Destination field mappings are not applied. Values: the approved values once the document is approved; before that the current
/// review values (with the reviewer's saved edits), or the extracted values when there is no review. When a field has several
/// candidate values the best one is used, as the export does.
/// </summary>
public sealed class DocumentDataExport
{
    public static readonly IReadOnlyList<string> Formats = ["json", "xml", "csv", "xlsx"];

    private readonly IReviewRepository _reviews;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;
    private readonly IExportMappingResolver _schemas;
    private readonly IExtractionStorageService _extractions;
    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    public DocumentDataExport(IReviewRepository reviews, BoldIdp.Domain.IDocumentRepository documents, IExportMappingResolver schemas, IExtractionStorageService extractions,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null, BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _scope = scope;
        _versions = versions;
        _reviews = reviews;
        _documents = documents;
        _schemas = schemas;
        _extractions = extractions;
    }

    /// <summary>Null when the document is unknown, is outside the caller's schemas or has no data yet.</summary>
    public async Task<DocumentExportFile?> ExportAsync(Guid tenantId, Guid documentId, string format, CancellationToken ct)
    {
        var document = await _documents.GetByIdAsync(documentId, ct);
        if (document is null || !BoldIdp.Application.Documents.DocumentScope.Covers(await BoldIdp.Application.Documents.DocumentScope.ForCallerAsync(_scope, ct), document)) return null;

        var reviews = await _reviews.GetByDocumentIdAsync(tenantId, documentId, ct);
        var approved = reviews.Where(r => r.ReviewStatus == BoldIdp.Domain.Reviews.ReviewStatus.Approved && r.ApprovedData is not null).OrderByDescending(r => r.CompletedAt).FirstOrDefault();
        var active = reviews.Where(r => r.ReviewStatus is BoldIdp.Domain.Reviews.ReviewStatus.NeedsReview or BoldIdp.Domain.Reviews.ReviewStatus.InReview).OrderByDescending(r => r.CreatedAt).FirstOrDefault();

        IReadOnlyList<DocumentExtractionField> fields;
        IReadOnlyList<DocumentExtractionField> originals;
        if (approved is not null) { fields = approved.ApprovedData!.Fields; originals = approved.OriginalFields; }
        else if (active is not null) { fields = active.GetEffectiveFields(); originals = active.OriginalFields; }
        else
        {
            var extraction = await _extractions.GetExtractionByDocumentIdAsync(documentId, ct);
            if (extraction is null) return null;
            fields = extraction.Fields;
            originals = extraction.Fields;
        }

        // The schema's package, or the last definition of a disabled or deleted one; failing both, the copy pinned to the document's review.
        var package = (await _schemas.ResolveAsync(document.SchemaName, ct)).Package ?? await PinnedAsync(approved ?? active ?? reviews.OrderByDescending(r => r.CreatedAt).FirstOrDefault(), ct);
        JsonObject payload;
        if (package is not null)
        {
            var losing = Reviews.Workspace.BestValue.LosingIds(originals, package.Schema);
            payload = StructuredPayload.Build(package.Schema, fields.Where(f => !losing.Contains(f.Id)).ToList());
        }
        else
        {
            // No schema package: the fields as they are, one value each.
            payload = new JsonObject();
            foreach (var g in fields.GroupBy(f => f.FieldName, StringComparer.OrdinalIgnoreCase)) payload[g.Key] = g.First().FieldValue;
        }

        var baseName = SafeFileName(Path.GetFileNameWithoutExtension(document.DisplayFileName ?? documentId.ToString("N")));
        return Write(payload, format, baseName);
    }

    private async Task<BoldIdp.Domain.SchemaPackages.SchemaPackage?> PinnedAsync(Review? review, CancellationToken ct) =>
        review is not null && _versions is not null && await _versions.GetPinAsync(review.Id, ct) is { } pin
            ? await _versions.GetAsync(pin.PackageId, pin.Version, ct)
            : null;

    public static DocumentExportFile? Write(JsonObject payload, string format, string baseName)
    {
        using var doc = JsonDocument.Parse(payload.ToJsonString());
        var tree = StructuredPayload.ToTree(doc.RootElement);
        return format.ToLowerInvariant() switch
        {
            "json" => new($"{baseName}.json", "application/json", Encoding.UTF8.GetBytes(payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }))),
            "xml" => new($"{baseName}.xml", "application/xml",
                Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + Environment.NewLine + StructuredPayload.ToXml(tree))),
            "csv" => new($"{baseName}.csv", "text/csv", Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(StructuredPayload.ToCsv(tree))).ToArray()),
            "xlsx" or "excel" => new($"{baseName}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", XlsxWriter.Build(Sheets(tree))),
            _ => null,
        };
    }

    /// <summary>
    /// Workbook layout: a "Document" sheet with one Field / Value row per single value (group members as "Group.Field"), and one sheet
    /// per table with its column headers and one row per table row.
    /// </summary>
    public static IReadOnlyList<XlsxSheet> Sheets(IReadOnlyDictionary<string, object?> payload)
    {
        var values = new List<IReadOnlyList<string?>> { new[] { "Field", "Value" } };
        var tables = new List<XlsxSheet>();
        void Walk(IReadOnlyDictionary<string, object?> node, string prefix)
        {
            foreach (var (key, value) in node)
            {
                var path = prefix.Length == 0 ? key : $"{prefix}.{key}";
                switch (value)
                {
                    case IReadOnlyDictionary<string, object?> group:
                        Walk(group, path);
                        break;
                    case string text:
                        values.Add(new[] { path, text });
                        break;
                    case IEnumerable<object?> list:
                        var rows = list.ToList();
                        if (rows.All(r => r is IReadOnlyDictionary<string, object?>))
                        {
                            var columns = rows.Cast<IReadOnlyDictionary<string, object?>>().SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                            var sheet = new List<IReadOnlyList<string?>> { columns };
                            sheet.AddRange(rows.Cast<IReadOnlyDictionary<string, object?>>().Select(r => (IReadOnlyList<string?>)columns.Select(c => Text(r.TryGetValue(c, out var v) ? v : null)).ToList()));
                            tables.Add(new XlsxSheet(key, sheet));
                        }
                        else
                        {
                            values.Add(new[] { path, string.Join("; ", rows.Select(Text)) });
                        }

                        break;
                    default:
                        values.Add(new[] { path, Text(value) });
                        break;
                }
            }
        }

        Walk(payload, string.Empty);
        return [new XlsxSheet("Document", values), .. tables];
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        IReadOnlyDictionary<string, object?> => null,
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return clean.Length == 0 ? "document" : clean;
    }
}
