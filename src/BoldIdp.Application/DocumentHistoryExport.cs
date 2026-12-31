using System.Text;
using System.Text.Json;
using BoldIdp.Application.Exports;
using MediatR;

namespace BoldIdp.Application.Documents;

/// <summary>The history of a document as a CSV or JSON file. Used by the server and by BoldIdp.Hosting.</summary>
public sealed class DocumentHistoryExport(IMediator mediator)
{
    public static bool IsKnownFormat(string? format) => IsCsv(format) || string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when the document does not exist. The caller checks the format and the right to download first.</summary>
    public async Task<DocumentExportFile?> ExportAsync(GetDocumentHistoryQuery query, string format, string? viewerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var isCsv = IsCsv(format);
        var events = await mediator.Send(query, cancellationToken);
        if (events is null)
        {
            return null;
        }

        // The file content is the history as it was requested; the export itself is recorded afterwards, so it never appears inside its own file.
        await mediator.Send(new RecordExportGeneratedCommand(query.DocumentId, query.TenantId, ExportAuditRecorder.DocumentHistoryExport, isCsv ? "csv" : "json", viewerId), cancellationToken);

        if (!isCsv)
        {
            return new DocumentExportFile($"document-{query.DocumentId}-history.json", "application/json",
                JsonSerializer.SerializeToUtf8Bytes(events, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }

        var sb = new StringBuilder("Timestamp,Category,Source,EventType,Description,PerformedBy,CorrelationId,DocumentId,ReviewId,Metadata\n");
        foreach (var e in events)
        {
            sb.Append(string.Join(',', Csv(e.Timestamp.ToString("o")), Csv(e.Category), Csv(e.Source), Csv(e.EventType), Csv(e.Description), Csv(e.User), Csv(e.CorrelationId), Csv(e.DocumentId.ToString()), Csv(e.ReviewId?.ToString()), Csv(JsonSerializer.Serialize(e.AdditionalMetadata)))).Append('\n');
        }

        return new DocumentExportFile($"document-{query.DocumentId}-history.csv", "text/csv", Encoding.UTF8.GetBytes(sb.ToString()));
    }

    private static bool IsCsv(string? format) => string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);

    // A value that starts like a formula gets a quote in front, so that a spreadsheet does not run it.
    private static string Csv(string? v)
    {
        v ??= string.Empty;
        if (v.Length > 0 && "=+-@\t\r".Contains(v[0]))
        {
            v = "'" + v;
        }

        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }
}
