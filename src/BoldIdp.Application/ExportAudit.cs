using BoldIdp.Domain;
using MediatR;

namespace BoldIdp.Application.Documents;

/// <summary>Records that a manual export file was generated (<see cref="HistoryEventTypes.ExportGenerated"/>). Queue/start/success/failure belong to the future integration runtime.</summary>
public sealed record RecordExportGeneratedCommand(Guid DocumentId, Guid? TenantId, string ExportType, string Format, string? GeneratedBy) : IRequest<Unit>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest;

public static class ExportAuditRecorder
{
    public const string DocumentHistoryExport = "DocumentHistory";
    public const string ReviewAuditExport = "ReviewAudit";

    /// <summary>Adds the ExportGenerated entry to the document's audit trail, which feeds the canonical document history.</summary>
    public static async Task RecordAsync(BoldIdp.Domain.IDocumentRepository documents, DocumentContext document, string exportType, string format, string? generatedBy, CancellationToken cancellationToken)
    {
        document.AddAudit(HistoryEventTypes.ExportGenerated, generatedBy, metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["documentId"] = document.Id.ToString(),
            ["exportType"] = exportType,
            ["format"] = format.ToLowerInvariant(),
            ["generatedBy"] = generatedBy ?? "system",
            ["generatedAt"] = DateTime.UtcNow.ToString("O")
        });
        await documents.UpsertAsync(document, cancellationToken);
    }
}

public sealed class RecordExportGeneratedCommandHandler : IRequestHandler<RecordExportGeneratedCommand, Unit>
{
    private readonly BoldIdp.Domain.IDocumentRepository _documents;

    public RecordExportGeneratedCommandHandler(BoldIdp.Domain.IDocumentRepository documents) => _documents = documents;

    public async Task<Unit> Handle(RecordExportGeneratedCommand request, CancellationToken cancellationToken)
    {
        var document = await _documents.GetByIdAsync(request.DocumentId, cancellationToken);
        if (document is null || !DocumentViewerSecurity.HasTenantAccess(document, request.TenantId))
        {
            return Unit.Value;
        }

        await ExportAuditRecorder.RecordAsync(_documents, document, request.ExportType, request.Format, request.GeneratedBy, cancellationToken);
        return Unit.Value;
    }
}
