using System.Security.Claims;
using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Processing;
using BoldIdp.Application.StatusTracking;
using BoldIdp.Contracts.Common;
using BoldIdp.Contracts.Documents;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using ProcessingJobProgressDto = BoldIdp.Application.DTOs.ProcessingJobProgressDto;

namespace BoldIdp.Hosting;

internal sealed class DocumentsGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Documents)), IBoldIdpDocuments
{
    public Task<UploadDocumentResponse> UploadAsync(BoldIdpCaller caller, string fileName, string contentType, ReadOnlyMemory<byte> content, string? sourceSystem = null, string? sourceDocumentType = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            if (content.IsEmpty) throw Invalid(nameof(content), "A document file is required.");
            if (content.Length > UploadDocumentCommandValidator.MaxFileBytes) throw Invalid(nameof(content), "The file is larger than 50 MB.");
            return SendAsync(call, new UploadDocumentCommand(new UploadDocumentRequest
            {
                TenantId = DefaultTenant.Id,
                UserId = Who(call).UserId,
                FileName = fileName,
                ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
                ContentBytes = content.ToArray(),
                SourceSystem = sourceSystem,
                SourceDocumentType = sourceDocumentType
            }));
        }, cancellationToken);

    public Task<DocumentPage> ListAsync(BoldIdpCaller caller, DocumentFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var f = filter ?? new DocumentFilter();
            var answer = await SendAsync(call, new GetDocumentsQuery(f.Status, f.DocumentType, f.AssignedTo, f.Confidence, f.Source, f.Search, Tenant(call), f.Schema, f.Page, f.PageSize, f.Stage, f.From, f.To));
            var items = Data(answer);
            return new DocumentPage(items, answer.TotalCount ?? items.Count);
        }, cancellationToken);

    public Task<DocumentRepositoryDto> GetAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentDetailQuery(documentId, Tenant(call)))), cancellationToken);

    public Task<DocumentRepositoryViewDto> GetRepositoryAsync(BoldIdpCaller caller, RepositoryFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var page = filter is null
                ? null
                : new DocumentPageRequest(Math.Clamp(filter.Page, 1, 1_000_000), Math.Clamp(filter.PageSize, 1, DocumentPageRequest.MaxPageSize), filter.Status, filter.Search, filter.DocumentType, filter.Schema, filter.Source, filter.Approval);
            return Data(await SendAsync(call, new GetDocumentRepositoryQuery(Tenant(call), page)));
        }, cancellationToken);

    public Task<HomeDocumentsDto> GetHomeAsync(BoldIdpCaller caller, DateTimeOffset? firstDay = null, int days = 7, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetHomeDocumentsQuery(firstDay, days))), cancellationToken);

    public Task<IReadOnlyList<DocumentConfidenceDto>> GetConfidencesAsync(BoldIdpCaller caller, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentConfidencesQuery(documentIds.ToList()))), cancellationToken);

    public Task<DocumentRepositoryViewDto> GetRecentAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetRecentDocumentsQuery(Tenant(call)))), cancellationToken);

    public Task<DocumentStatusDto> GetStatusAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, _ => new GetDocumentStatusQuery(documentId), cancellationToken);

    public Task<DocumentExtractionDto> GetFieldsAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new GetDocumentExtractionQuery(documentId, Viewer(call), Tenant(call)), cancellationToken);

    public Task<DocumentClassificationDto> GetClassificationAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new GetDocumentClassificationQuery(documentId, Tenant(call)), cancellationToken);

    public Task<DocumentClassificationDto> ChangeTypeAsync(BoldIdpCaller caller, Guid documentId, string documentType, string reason, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new OverrideDocumentClassificationCommand(documentId, documentType, reason, Tenant(call), Viewer(call)), cancellationToken);

    public Task<OcrResultResponse> GetOcrTextAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentOcrQuery(documentId, Tenant(call)))), cancellationToken);

    public Task<DocumentContentInfoDto> GetContentInfoAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentContentInfoQuery(documentId, Viewer(call), Tenant(call), CanDownload(call)))), cancellationToken);

    public Task<DocumentFile> OpenFileAsync(BoldIdpCaller caller, Guid documentId, bool download = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            if (download && !CanDownload(call)) throw new BoldIdpForbiddenException(BoldIdpRuntime.NoDownload);
            var file = await SendAsync(call, new GetDocumentContentQuery(documentId, Viewer(call), Tenant(call), download));
            if (file is not { Found: true, Forbidden: false }) throw NoDocument();
            return new DocumentFile(file.FileName, file.ContentType, file.ContentStream);
        }, cancellationToken);

    public Task<DocumentInvestigationDto> GetDetailsAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new GetDocumentInvestigationQuery(documentId, CanDownload(call), Tenant(call)), cancellationToken);

    public Task<RepositorySummaryDto> GetSummaryAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new GetDocumentSummaryQuery(documentId, Tenant(call)), cancellationToken);

    public Task<IReadOnlyList<RepositoryFieldDto>> GetFieldListAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => new GetDocumentFieldsQuery(documentId, Tenant(call)), cancellationToken);

    public Task<IReadOnlyList<DocumentHistoryEventDto>> GetHistoryAsync(BoldIdpCaller caller, Guid documentId, HistoryFilter? filter = null, CancellationToken cancellationToken = default) =>
        FindAsync(caller, call => History(call, documentId, filter), cancellationToken);

    public Task<DocumentExportFile> ExportHistoryAsync(BoldIdpCaller caller, Guid documentId, string format, HistoryFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            if (!DocumentHistoryExport.IsKnownFormat(format)) throw Invalid(nameof(format), "Format must be csv or json.");
            return await call.Services.GetRequiredService<DocumentHistoryExport>().ExportAsync(History(call, documentId, filter), format, Viewer(call), call.CancellationToken) ?? throw NoDocument();
        }, cancellationToken);

    public Task<DocumentExportFile> ExportDataAsync(BoldIdpCaller caller, Guid documentId, string format, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            if (format is null || !DocumentDataExport.Formats.Contains(format.ToLowerInvariant())) throw Invalid(nameof(format), "Format must be json, xml, csv or xlsx.");
            return await call.Services.GetRequiredService<DocumentDataExport>().ExportAsync(Tenant(call), documentId, format, call.CancellationToken)
                ?? throw new BoldIdpNotFoundException("The document does not exist or has no data to export yet.");
        }, cancellationToken);

    public Task<ReprocessResult> ReprocessAsync(BoldIdpCaller caller, Guid documentId, bool reextract = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var result = await RequestReprocessAsync(call, [documentId], reextract);
            if (result.Queued.Count == 1) return result;
            throw Skipped(result.Skipped.FirstOrDefault()?.Reason ?? DocumentReprocessService.NotAllowedReason, DocumentReprocessService.NotFoundReason);
        }, cancellationToken);

    public Task<ReprocessResult> ReprocessManyAsync(BoldIdpCaller caller, IReadOnlyList<Guid> documentIds, bool reextract = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            CheckCount(documentIds, DocumentReprocessService.MaxDocumentsPerRequest, "reprocessed");
            return RequestReprocessAsync(call, documentIds, reextract);
        }, cancellationToken);

    public Task<ReprocessResult> ReprocessGroupAsync(BoldIdpCaller caller, string group, bool reextract = false, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await RequestReprocessAsync(call, await CandidatesAsync(call, group), reextract), cancellationToken);

    public Task<int> CountReprocessGroupAsync(BoldIdpCaller caller, string group, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => (await CandidatesAsync(call, group)).Count, cancellationToken);

    public Task<DocumentDeleteResult> DeleteAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var result = await RequestDeleteAsync(call, [documentId]);
            if (result.Deleted.Count == 1) return result;
            throw Skipped(result.Skipped.FirstOrDefault()?.Reason ?? DocumentDeleteService.FailedReason, DocumentDeleteService.NotFoundReason);
        }, cancellationToken);

    public Task<DocumentDeleteResult> DeleteManyAsync(BoldIdpCaller caller, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            CheckCount(documentIds, DocumentDeleteService.MaxDocumentsPerRequest, "deleted");
            return RequestDeleteAsync(call, documentIds);
        }, cancellationToken);

    public Task<DocumentViewerMetadataDto> GetViewerMetadataAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentViewerMetadataQuery(documentId, Viewer(call), Tenant(call), CanDownload(call)))), cancellationToken);

    public Task<DocumentViewerWorkspaceDto> GetViewerWorkspaceAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentViewerWorkspaceQuery(documentId, Viewer(call), Tenant(call), CanDownload(call)))), cancellationToken);

    public Task<DocumentReviewWorkspaceDto> GetReviewWorkspaceAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var canReview = ViewerRights.CanReview(call.Principal);
            return Data(await SendAsync(call, new GetDocumentReviewWorkspaceQuery(documentId, Viewer(call), Tenant(call), canReview, CanDownload(call), canReview, canReview, canReview, canReview)));
        }, cancellationToken);

    public Task<DocumentDashboardSummaryDto> GetDashboardSummaryAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDocumentDashboardSummaryQuery(Tenant(call)))), cancellationToken);

    public Task<DashboardResponse> GetDashboardAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => Data(await SendAsync(call, new GetDashboardQuery())), cancellationToken);

    public Task<ProcessingJobProgressDto> GetJobProgressAsync(BoldIdpCaller caller, Guid jobId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await SendAsync(call, new GetProcessingJobProgressQuery(jobId)) ?? throw new BoldIdpNotFoundException("The job was not found."), cancellationToken);

    private Task<T> FindAsync<T>(BoldIdpCaller caller, Func<Call, IRequest<T?>> request, CancellationToken cancellationToken, [System.Runtime.CompilerServices.CallerMemberName] string method = "") where T : class =>
        RunAsync(caller, async call => await SendAsync(call, request(call)) ?? throw NoDocument(), cancellationToken, method);

    private static Task<ReprocessResult> RequestReprocessAsync(Call call, IReadOnlyList<Guid> ids, bool reextract) =>
        call.Services.GetRequiredService<DocumentReprocessService>().RequestAsync(Tenant(call), ids, reextract, UserName(call), call.CancellationToken, Viewer(call));

    private static Task<DocumentDeleteResult> RequestDeleteAsync(Call call, IReadOnlyList<Guid> ids) =>
        call.Services.GetRequiredService<DocumentDeleteService>().DeleteAsync(Tenant(call), ids, new AdminActor(Who(call).UserId, UserName(call)), call.CancellationToken);

    private static Task<IReadOnlyList<Guid>> CandidatesAsync(Call call, string group) => ReprocessScopes.IsKnown(group)
        ? call.Services.GetRequiredService<DocumentReprocessService>().CandidatesAsync(Tenant(call), group, call.CancellationToken)
        : throw Invalid(nameof(group), $"The group must be one of: {string.Join(", ", ReprocessScopes.All)}.");

    private static void CheckCount(IReadOnlyList<Guid> documentIds, int most, string done)
    {
        ArgumentNullException.ThrowIfNull(documentIds);
        if (documentIds.Count == 0) throw Invalid(nameof(documentIds), "Select at least one document.");
        if (documentIds.Count > most) throw Invalid(nameof(documentIds), $"At most {most} documents can be {done} at once.");
    }

    private static GetDocumentHistoryQuery History(Call call, Guid documentId, HistoryFilter? filter) =>
        new(documentId, Tenant(call), filter?.Category, filter?.PerformedBy, filter?.EventType, filter?.From, filter?.To);

    private static T Data<T>(ApiResponse<T> answer) => answer is { Succeeded: true, Data: { } data } ? data : throw new BoldIdpNotFoundException(answer.Message);

    private static T Data<T>(DocumentViewerAccessResult<T> answer) =>
        answer.Forbidden ? throw new BoldIdpForbiddenException("The caller may not see this document.")
        : answer is { Found: true, Data: { } data } ? data : throw NoDocument();

    private static Guid Tenant(Call call) => Who(call).TenantId;

    private static string? Viewer(Call call) => ViewerRights.ViewerId(call.Principal);

    private static bool CanDownload(Call call) => ViewerRights.CanDownload(call.Principal);

    private static BoldIdpException Skipped(string reason, string notFound) => reason == notFound ? new BoldIdpNotFoundException(reason) : new BoldIdpConflictException(reason);

    private static BoldIdpNotFoundException NoDocument() => new("The document was not found.");
}
