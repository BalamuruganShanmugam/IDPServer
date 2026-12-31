using BoldIdp.Application.Exports;
using BoldIdp.Application.Processing;
using BoldIdp.Contracts.Documents;
using ProcessingJobProgressDto = BoldIdp.Application.DTOs.ProcessingJobProgressDto;

namespace BoldIdp.Hosting;

/// <summary>Upload documents and read what Bold IDP found in them.</summary>
public interface IBoldIdpDocuments
{
    /// <summary>Stores a file and starts reading it in the background. The caller is recorded as the uploader. Permission: Documents.Upload.</summary>
    /// <param name="caller">Who uploads.</param>
    /// <param name="fileName">The file name, ending in .pdf, .png, .jpg or .jpeg.</param>
    /// <param name="contentType">For example <c>application/pdf</c>.</param>
    /// <param name="content">The file, at most 50 MB.</param>
    /// <param name="sourceSystem">Where the file comes from, for example the name of your app. Documents can be filtered by it.</param>
    /// <param name="sourceDocumentType">The type the file has in that system.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>The ID of the new document. Ask <see cref="GetStatusAsync"/> when it is finished.</returns>
    /// <exception cref="BoldIdpValidationException">The file is empty, too large or of another type.</exception>
    Task<UploadDocumentResponse> UploadAsync(BoldIdpCaller caller, string fileName, string contentType, ReadOnlyMemory<byte> content, string? sourceSystem = null, string? sourceDocumentType = null, CancellationToken cancellationToken = default);

    /// <summary>How far the document is. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentStatusDto> GetStatusAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The fields and values read from the document. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentExtractionDto> GetFieldsAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The document's data as a file: the approved values, or the current ones before the approval. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="format"><c>json</c>, <c>xml</c>, <c>csv</c> or <c>xlsx</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document, or it has no data yet.</exception>
    /// <exception cref="BoldIdpValidationException">The format is unknown.</exception>
    Task<DocumentExportFile> ExportDataAsync(BoldIdpCaller caller, Guid documentId, string format, CancellationToken cancellationToken = default);

    /// <summary>The documents the caller may see, newest first. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="filter">Which documents, and which page. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<DocumentPage> ListAsync(BoldIdpCaller caller, DocumentFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>One document with its status, type, confidence and export. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentRepositoryDto> GetAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The documents the caller may see, with their reviews and exports. With a filter: one page, with the counts for the tabs and the
    /// values for the filters of a documents page. Needs a signed-in caller.
    /// </summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="filter">Which page, and which documents. Leave it out for every document, which is slow for many.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<DocumentRepositoryViewDto> GetRepositoryAsync(BoldIdpCaller caller, RepositoryFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>For a home page: the newest documents that need review, failed or are being processed, and how many arrived per day. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="firstDay">The start of the first day to count, in the time zone of the caller. Leave it out to count up to today, in UTC.</param>
    /// <param name="days">How many days to count, from 1 to 31.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<HomeDocumentsDto> GetHomeAsync(BoldIdpCaller caller, DateTimeOffset? firstDay = null, int days = 7, CancellationToken cancellationToken = default);

    /// <summary>How sure Bold IDP is about some documents. Documents that do not exist or that the caller may not see are left out. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentIds">The documents. Only the first 100 are answered.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<DocumentConfidenceDto>> GetConfidencesAsync(BoldIdpCaller caller, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken = default);

    /// <summary>The five newest documents, and how many there are. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<DocumentRepositoryViewDto> GetRecentAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Which type Bold IDP gave the document, and how sure it is. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentClassificationDto> GetClassificationAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Corrects the type of a document. Permission: Documents.Classify.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="documentType">The right type.</param>
    /// <param name="reason">Why it is changed. It is written to the history.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpValidationException">The type or the reason is missing.</exception>
    /// <exception cref="BoldIdpLockedException">Another person reviews the document.</exception>
    /// <exception cref="BoldIdpConflictException">The state of the document does not allow it.</exception>
    Task<DocumentClassificationDto> ChangeTypeAsync(BoldIdpCaller caller, Guid documentId, string documentType, string reason, CancellationToken cancellationToken = default);

    /// <summary>The text that OCR read from a scan. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document, or it has no OCR text. A PDF that already contains text does not need OCR.</exception>
    Task<OcrResultResponse> GetOcrTextAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The type of the stored file, and whether the caller may download it. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentContentInfoDto> GetContentInfoAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Opens the file for viewing or downloading. Images are given as PDF for viewing. Dispose the content afterwards. It is written to the history. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="download">True for the original file, as a download. Only a Tenant Administrator, a Manual Review Operator and a Processing Supervisor may do this.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpForbiddenException">The caller may not download files.</exception>
    Task<DocumentFile> OpenFileAsync(BoldIdpCaller caller, Guid documentId, bool download = false, CancellationToken cancellationToken = default);

    /// <summary>The document with its summary, progress, review and what the caller may do. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentInvestigationDto> GetDetailsAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>How many fields were read, and how sure Bold IDP is. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<RepositorySummaryDto> GetSummaryAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The fields as a flat list with their place on the page. <see cref="GetFieldsAsync"/> also has tables. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<IReadOnlyList<RepositoryFieldDto>> GetFieldListAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>What happened to the document, and who did it. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="filter">Only some events. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<IReadOnlyList<DocumentHistoryEventDto>> GetHistoryAsync(BoldIdpCaller caller, Guid documentId, HistoryFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>The history as a file. Only for a Tenant Administrator, a Manual Review Operator and a Processing Supervisor, as every download.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="format"><c>csv</c> or <c>json</c>.</param>
    /// <param name="filter">Only some events. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpForbiddenException">The caller may not download files.</exception>
    /// <exception cref="BoldIdpValidationException">The format is unknown.</exception>
    Task<DocumentExportFile> ExportHistoryAsync(BoldIdpCaller caller, Guid documentId, string format, HistoryFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>Matches a document again with the current schemas. An open review is replaced by a new one. Permission: Documents.Classify.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="reextract">True to read the file again as well. Otherwise the saved values are used.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpConflictException">The document is approved, rejected, still processed, or reviewed by another person.</exception>
    Task<ReprocessResult> ReprocessAsync(BoldIdpCaller caller, Guid documentId, bool reextract = false, CancellationToken cancellationToken = default);

    /// <summary>Does the same as <see cref="ReprocessAsync"/> for many documents. Documents that cannot be processed are listed with the reason. Permission: Documents.Classify.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentIds">At most 500 documents.</param>
    /// <param name="reextract">True to read the files again as well.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">There is no document, or there are too many.</exception>
    Task<ReprocessResult> ReprocessManyAsync(BoldIdpCaller caller, IReadOnlyList<Guid> documentIds, bool reextract = false, CancellationToken cancellationToken = default);

    /// <summary>Does the same as <see cref="ReprocessAsync"/> for a whole group. Permission: Documents.Classify.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="group"><c>unclassified</c>, <c>failed</c> or <c>notApproved</c>.</param>
    /// <param name="reextract">True to read the files again as well.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The group is unknown.</exception>
    Task<ReprocessResult> ReprocessGroupAsync(BoldIdpCaller caller, string group, bool reextract = false, CancellationToken cancellationToken = default);

    /// <summary>How many documents <see cref="ReprocessGroupAsync"/> would process now. Permission: Documents.Classify.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="group"><c>unclassified</c>, <c>failed</c> or <c>notApproved</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The group is unknown.</exception>
    Task<int> CountReprocessGroupAsync(BoldIdpCaller caller, string group, CancellationToken cancellationToken = default);

    /// <summary>Deletes a document with its file, values and reviews. This cannot be undone. Permission: Documents.Upload.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpConflictException">The document is still processed, or someone reviews it.</exception>
    Task<DocumentDeleteResult> DeleteAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Deletes many documents. This cannot be undone. Documents that cannot be deleted are listed with the reason. Permission: Documents.Upload.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentIds">At most 500 documents.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">There is no document, or there are too many.</exception>
    Task<DocumentDeleteResult> DeleteManyAsync(BoldIdpCaller caller, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken = default);

    /// <summary>What a document viewer needs to know about the file. The addresses in it belong to the Bold IDP server; use <see cref="OpenFileAsync"/> instead. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentViewerMetadataDto> GetViewerMetadataAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The same with the places to highlight on the page. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentViewerWorkspaceDto> GetViewerWorkspaceAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The document, its progress, type, values and review in one answer. To work on a review, use <see cref="IBoldIdpReviews.GetAsync"/>. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpForbiddenException">Only a Tenant Administrator may see it, and only while the document waits for a review.</exception>
    Task<DocumentReviewWorkspaceDto> GetReviewWorkspaceAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>How many documents are in each state. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<DocumentDashboardSummaryDto> GetDashboardSummaryAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>How many documents reached each step, and the newest ones. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<DashboardResponse> GetDashboardAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>How far a processing job is. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such job.</exception>
    Task<ProcessingJobProgressDto> GetJobProgressAsync(BoldIdpCaller caller, Guid jobId, CancellationToken cancellationToken = default);
}
