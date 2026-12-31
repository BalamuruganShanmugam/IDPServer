using BoldIdp.Application.Exports;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Assignment;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Contracts.Documents;

namespace BoldIdp.Hosting;

/// <summary>Bold IDP inside your app. Register it with <c>AddBoldIdp</c> and ask for it in a constructor. Safe to use from several requests at once.</summary>
/// <remarks>
/// Every method that takes a caller throws <see cref="BoldIdpSignInRequiredException"/> without a valid one, and
/// <see cref="BoldIdpForbiddenException"/> when the caller's roles do not include the permission named at the method.
/// </remarks>
public interface IBoldIdpClient
{
    /// <summary>Upload documents and read what Bold IDP found in them.</summary>
    IBoldIdpDocuments Documents { get; }

    /// <summary>Check, correct and approve documents.</summary>
    IBoldIdpReviews Reviews { get; }

    /// <summary>See how approved documents were sent to the destinations.</summary>
    IBoldIdpExports Exports { get; }

    /// <summary>Manage where approved documents are sent to.</summary>
    IBoldIdpDestinations Destinations { get; }

    /// <summary>Manage the secrets that destinations and sources use by name, as <c>env:ERP_TOKEN</c>.</summary>
    IBoldIdpEnvironmentVariables EnvironmentVariables { get; }

    /// <summary>Take documents from Microsoft 365 and Gmail mailboxes.</summary>
    IBoldIdpEmailSources EmailSources { get; }

    /// <summary>Take documents from SFTP servers.</summary>
    IBoldIdpSftpSources SftpSources { get; }

    /// <summary>Take documents from folders.</summary>
    IBoldIdpFolderSources FolderSources { get; }

    /// <summary>Take documents that other systems send.</summary>
    IBoldIdpApiSources ApiSources { get; }

    /// <summary>Manage SharePoint, OneDrive and older email sources.</summary>
    IBoldIdpOtherSources OtherSources { get; }

    /// <summary>Manage the types of documents, with their fields and rules.</summary>
    IBoldIdpSchemas Schemas { get; }

    /// <summary>Manage the AI service.</summary>
    IBoldIdpAi Ai { get; }

    /// <summary>Read numbers and errors for a dashboard.</summary>
    IBoldIdpMonitoring Monitoring { get; }

    /// <summary>See what administrators changed.</summary>
    IBoldIdpAdminAudit AdminAudit { get; }

    /// <summary>See whether Bold IDP is ready.</summary>
    IBoldIdpHealth Health { get; }

    /// <summary>Manage the users. Only when Bold IDP signs users in.</summary>
    IBoldIdpUsers Users { get; }

    /// <summary>Log in and out, accept invitations and set passwords. Only when Bold IDP signs users in.</summary>
    IBoldIdpAuth Auth { get; }
}

/// <summary>Check, correct and approve documents.</summary>
public interface IBoldIdpReviews
{
    /// <summary>The reviews the caller may see. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="filter">Which reviews, and which page. Leave it out for the first 10.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A filter value is wrong.</exception>
    Task<ReviewQueueResponse> ListAsync(BoldIdpCaller caller, ReviewFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>Everything a review page shows: fields, values, problems and whether the review can be approved. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    Task<ReviewWorkspaceResponse> GetAsync(BoldIdpCaller caller, Guid reviewId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the review for work, so that nobody else can change it. Keep the returned SessionId, LockGeneration and RowVersion
    /// for the next calls, and call <see cref="KeepLockAsync"/> while the page is open. Permission: Review.Work.
    /// </summary>
    /// <param name="caller">Who works on it.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="sessionId">Only when the same page is opened again, for example after a refresh: the SessionId it already had.</param>
    /// <param name="lockGeneration">Only together with <paramref name="sessionId"/>: the LockGeneration it already had.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpLockedException">Another user has it open, or the caller has it open in another window (LockedBy is then the caller).</exception>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpConflictException">The review is already finished.</exception>
    Task<ReviewLockResponse> LockAsync(BoldIdpCaller caller, Guid reviewId, Guid? sessionId = null, long? lockGeneration = null, CancellationToken cancellationToken = default);

    /// <summary>Keeps the review open for the caller. Call it about every 30 seconds; without it the lock ends after about 90 seconds. Permission: Review.Work.</summary>
    /// <param name="caller">Who works on it.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="sessionId">The SessionId from <see cref="LockAsync"/>.</param>
    /// <param name="lockGeneration">The LockGeneration from <see cref="LockAsync"/>.</param>
    /// <param name="userActive">False when the user has done nothing since the last call. The lock ends after a longer time without activity.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpLockedException">The caller no longer holds the lock.</exception>
    Task<HeartbeatReviewLockResponse> KeepLockAsync(BoldIdpCaller caller, Guid reviewId, Guid sessionId, long lockGeneration, bool userActive = true, CancellationToken cancellationToken = default);

    /// <summary>Closes the review so that others can open it. Does nothing when it is not locked. Permission: Review.Work.</summary>
    /// <param name="caller">Who worked on it.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="sessionId">The SessionId from <see cref="LockAsync"/>.</param>
    /// <param name="reason"><c>exit</c>, <c>logout</c>, <c>pageClose</c> or <c>admin</c>. It is written to the history.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The reason is unknown.</exception>
    Task UnlockAsync(BoldIdpCaller caller, Guid reviewId, Guid? sessionId = null, string? reason = null, CancellationToken cancellationToken = default);

    /// <summary>Saves corrected and confirmed fields without finishing the review. Permission: Review.Work.</summary>
    /// <param name="caller">Who works on it.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="draft">The changes. Use the RowVersion of the answer for the next call.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpLockedException">The caller does not hold the lock.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old.</exception>
    /// <exception cref="BoldIdpValidationException">A value does not fit its field.</exception>
    Task<SaveReviewDraftResponse> SaveDraftAsync(BoldIdpCaller caller, Guid reviewId, SaveReviewDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Approves the review. Bold IDP then sends the data to the destinations. Permission: Review.Work.</summary>
    /// <param name="caller">Who approves.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="approval">The lock and version values, and last changes if any.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">Fields are not resolved yet, or a rule fails; the fields are listed.</exception>
    /// <exception cref="BoldIdpLockedException">The caller does not hold the lock.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old, or the review is already finished.</exception>
    Task<ApproveReviewResponse> ApproveAsync(BoldIdpCaller caller, Guid reviewId, ApproveReview approval, CancellationToken cancellationToken = default);

    /// <summary>How many reviews are in each status, and for which reasons. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<ReviewStatsResponse> GetStatsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The signed record of every change in a review. Permission: Review.Audit.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="page">The page, starting at 1.</param>
    /// <param name="pageSize">How many on a page.</param>
    /// <param name="eventType">Only this kind of event.</param>
    /// <param name="fieldId">Only changes of this field.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpValidationException">A filter value is wrong.</exception>
    Task<ReviewAuditResponse> GetAuditAsync(BoldIdpCaller caller, Guid reviewId, int page = 1, int pageSize = 10, string? eventType = null, string? fieldId = null, CancellationToken cancellationToken = default);

    /// <summary>What happened to the document of a review. Permission: Review.Audit.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="filter">Only some events. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    Task<IReadOnlyList<DocumentHistoryEventDto>> GetHistoryAsync(BoldIdpCaller caller, Guid reviewId, HistoryFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>The record of every change as a file. Permission: Review.Audit.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="format"><c>json</c> or <c>csv</c>.</param>
    /// <param name="eventType">Only this kind of event.</param>
    /// <param name="fieldId">Only changes of this field.</param>
    /// <param name="from">Only from this time, for example <c>2026-12-31T00:00:00Z</c>.</param>
    /// <param name="to">Only up to this time.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpValidationException">The format or a filter value is wrong.</exception>
    Task<ReviewAuditExportResult> ExportAuditAsync(BoldIdpCaller caller, Guid reviewId, string format, string? eventType = null, string? fieldId = null, string? from = null, string? to = null, CancellationToken cancellationToken = default);

    /// <summary>Checks changes against the rules without saving them. Permission: Review.Work.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="fields">The changes to check.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    Task<ReviewWorkspaceValidationDto?> ValidateAsync(BoldIdpCaller caller, Guid reviewId, IReadOnlyList<ModifiedFieldDto> fields, CancellationToken cancellationToken = default);

    /// <summary>Chooses the schema for a document that Bold IDP could not match. The document is then processed with it. Permission: Review.Work.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="choice">The schema, and the lock and version values.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpLockedException">The caller does not hold the lock.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old, or the review is already finished.</exception>
    /// <exception cref="BoldIdpValidationException">There is no such schema.</exception>
    Task<ChooseReviewSchemaResponse> ChooseSchemaAsync(BoldIdpCaller caller, Guid reviewId, ChooseReviewSchema choice, CancellationToken cancellationToken = default);

    /// <summary>Rejects the review. The document is not exported. Permission: Review.Work.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="rejection">The reason, and the lock and version values.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpLockedException">The caller does not hold the lock.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old, or the review is already finished.</exception>
    /// <exception cref="BoldIdpValidationException">The reason is missing.</exception>
    Task<RejectReviewResponse> RejectAsync(BoldIdpCaller caller, Guid reviewId, RejectReview rejection, CancellationToken cancellationToken = default);

    /// <summary>The users who can work on reviews. Always empty when your app signs users in, because Bold IDP does not know them. Permission: Review.Assign.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<AssignableReviewerDto>> ListReviewersAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Gives the review to a user. When your app signs users in, it must check that this user exists and may review. Permission: Review.Assign.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="reviewerId">The user.</param>
    /// <param name="rowVersion">The RowVersion from the last answer.</param>
    /// <param name="notes">A note on it.</param>
    /// <param name="correlationId">Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old, or the review is already finished.</exception>
    /// <exception cref="BoldIdpValidationException">This user cannot review documents of this schema. When Bold IDP signs users in: there is no such user, or it may not review.</exception>
    Task<AssignReviewResponse> AssignAsync(BoldIdpCaller caller, Guid reviewId, Guid reviewerId, string? rowVersion, string? notes = null, Guid? correlationId = null, CancellationToken cancellationToken = default);

    /// <summary>Moves an assigned review to another user. When your app signs users in, it must check that this user exists and may review. Permission: Review.Assign.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="reviewId">The review.</param>
    /// <param name="reviewerId">The new user.</param>
    /// <param name="reason">Why it is moved.</param>
    /// <param name="rowVersion">The RowVersion from the last answer.</param>
    /// <param name="notes">A note on it.</param>
    /// <param name="correlationId">Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such review.</exception>
    /// <exception cref="BoldIdpConflictException">The RowVersion is old, or the review is already finished.</exception>
    /// <exception cref="BoldIdpValidationException">The reason is missing, or this user cannot review documents of this schema. When Bold IDP signs users in: there is no such user, or it may not review.</exception>
    Task<ReassignReviewResponse> ReassignAsync(BoldIdpCaller caller, Guid reviewId, Guid reviewerId, string reason, string? rowVersion, string? notes = null, Guid? correlationId = null, CancellationToken cancellationToken = default);
}

/// <summary>See how approved documents were sent to the destinations.</summary>
public interface IBoldIdpExports
{
    /// <summary>The exports, newest first. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">Only the exports of this document.</param>
    /// <param name="status">Only exports with this status, for example <c>Completed</c>.</param>
    /// <param name="page">The page, starting at 1.</param>
    /// <param name="pageSize">How many on a page, at most 100.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The status is unknown.</exception>
    Task<ExportListResponse> ListAsync(BoldIdpCaller caller, Guid? documentId = null, string? status = null, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);

    /// <summary>One export. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="exportId">The export.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such export.</exception>
    Task<ExportDetails> GetAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default);

    /// <summary>What happened to an export, in order. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="exportId">The export.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such export.</exception>
    Task<ExportHistoryResponse> GetHistoryAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default);

    /// <summary>Every try to deliver an export, with what was sent and answered. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="exportId">The export.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such export.</exception>
    Task<ExportAttemptsResponse> GetAttemptsAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default);

    /// <summary>The status of a document next to the export that matters most: one that failed or is unfinished comes before one that worked. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    Task<DocumentExportStatusResponse> GetDocumentStatusAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Whether the destinations work, and how many exports succeeded and failed. Permission: Review.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<ExportMonitoringSnapshot> GetMonitoringAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Sends an approved document to every destination that does not have it yet, for example when the destination was added later. Permission: Review.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such document.</exception>
    /// <exception cref="BoldIdpConflictException">The document is not approved, or every destination already has it.</exception>
    Task<ExportStarted> ExportDocumentAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Tries an export again that failed for good. Permission: Review.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="exportId">The export.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such export.</exception>
    /// <exception cref="BoldIdpConflictException">The export has another status, or its document or destination was deleted.</exception>
    Task<ManualRetryResult> RetryAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default);
}

/// <summary>Log in and out. Every method throws <see cref="BoldIdpNotAvailableException"/> when your app signs users in.</summary>
public interface IBoldIdpAuth
{
    /// <summary>Checks the email and password and starts an 8 hour session.</summary>
    /// <param name="email">The user's email address.</param>
    /// <param name="password">The user's password.</param>
    /// <param name="clientIpAddress">The address of the user's computer. Each address may try 20 times a minute, which slows down password guessing.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <returns>Keep the AccessToken where scripts in the browser cannot read it, for example in a secure, HTTP-only cookie.</returns>
    /// <exception cref="BoldIdpSignInRequiredException">The email or the password is wrong. The message does not say which.</exception>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    /// <exception cref="ArgumentException">The address is not an IP address.</exception>
    Task<LoginResponse> LoginAsync(string email, string password, string clientIpAddress, CancellationToken cancellationToken = default);

    /// <summary>Ends the caller's session. Needs a signed-in caller.</summary>
    /// <param name="caller">Who logs out.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task LogoutAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The signed-in user with roles. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<SessionResponse> GetSessionAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Whether an invitation link still works, and for whom it is. Your app shows the page the link opens.</summary>
    /// <param name="token">The value in the link.</param>
    /// <param name="clientIpAddress">The address of the user's computer. All open methods together may be called 20 times a minute from one address.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    Task<InvitationInfoDto> InspectInvitationAsync(string token, string clientIpAddress, CancellationToken cancellationToken = default);

    /// <summary>Sets the first password of an invited user, who can then log in.</summary>
    /// <param name="token">The value in the link.</param>
    /// <param name="password">The new password.</param>
    /// <param name="confirmPassword">The same password again.</param>
    /// <param name="clientIpAddress">The address of the user's computer. All open methods together may be called 20 times a minute from one address.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The link does not work any more, or the password is not allowed.</exception>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    Task<AcceptInvitationResponse> AcceptInvitationAsync(string token, string password, string confirmPassword, string clientIpAddress, CancellationToken cancellationToken = default);

    /// <summary>Sends a link for a new password. It does not say whether the address has an account, so that nobody can find out.</summary>
    /// <param name="email">The email address.</param>
    /// <param name="clientIpAddress">The address of the user's computer. All open methods together may be called 20 times a minute from one address.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    Task RequestPasswordResetAsync(string email, string clientIpAddress, CancellationToken cancellationToken = default);

    /// <summary>Whether a link for a new password still works, and for whom it is.</summary>
    /// <param name="token">The value in the link.</param>
    /// <param name="clientIpAddress">The address of the user's computer. All open methods together may be called 20 times a minute from one address.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    Task<PasswordResetInfoDto> InspectPasswordResetAsync(string token, string clientIpAddress, CancellationToken cancellationToken = default);

    /// <summary>Sets the new password and ends all sessions of the user.</summary>
    /// <param name="token">The value in the link.</param>
    /// <param name="password">The new password.</param>
    /// <param name="confirmPassword">The same password again.</param>
    /// <param name="clientIpAddress">The address of the user's computer. All open methods together may be called 20 times a minute from one address.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The link does not work any more, or the password is not allowed.</exception>
    /// <exception cref="BoldIdpTooManyAttemptsException">Too many attempts from this address.</exception>
    Task<ResetPasswordResponse> ResetPasswordAsync(string token, string password, string confirmPassword, string clientIpAddress, CancellationToken cancellationToken = default);
}

/// <summary>Which reviews to list.</summary>
public sealed record ReviewFilter
{
    /// <summary>The page, starting at 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>How many reviews on a page.</summary>
    public int PageSize { get; init; } = 10;

    /// <summary>Only reviews with one of these statuses, for example <c>NeedsReview</c>.</summary>
    public IReadOnlyList<string>? Status { get; init; }

    /// <summary>Only reviews assigned to this user: a user ID, or <c>me</c> for the caller.</summary>
    public string? AssignedTo { get; init; }

    /// <summary>Text to look for, for example in the document name.</summary>
    public string? Search { get; init; }

    /// <summary>Only reviews that were opened for one of these reasons, for example <c>LowConfidence</c>.</summary>
    public IReadOnlyList<string>? Reason { get; init; }

    /// <summary>Only reviews changed from this time on, for example <c>2026-12-31T00:00:00Z</c>.</summary>
    public string? UpdatedFrom { get; init; }

    /// <summary>Only reviews changed up to this time.</summary>
    public string? UpdatedTo { get; init; }

    /// <summary>What to sort by, for example <c>updatedAt</c>.</summary>
    public string? SortBy { get; init; }

    /// <summary><c>asc</c> or <c>desc</c>.</summary>
    public string? SortDirection { get; init; }
}

/// <summary>Changes to save in a review.</summary>
public sealed record SaveReviewDraft
{
    /// <summary>The RowVersion from the last answer. It shows that nobody changed the review in between.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The SessionId from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>The LockGeneration from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public long? LockGeneration { get; init; }

    /// <summary>The corrected or confirmed fields.</summary>
    public IReadOnlyList<ModifiedFieldDto>? Fields { get; init; }

    /// <summary>Table rows to add or delete.</summary>
    public IReadOnlyList<RowOperationDto>? RowOperations { get; init; }

    /// <summary>A note on the review.</summary>
    public string? Notes { get; init; }

    /// <summary>Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</summary>
    public Guid? CorrelationId { get; init; }
}

/// <summary>The approval of a review.</summary>
public sealed record ApproveReview
{
    /// <summary>The RowVersion from the last answer. It shows that nobody changed the review in between.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The SessionId from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>The LockGeneration from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public long? LockGeneration { get; init; }

    /// <summary>Last corrected or confirmed fields, saved together with the approval.</summary>
    public IReadOnlyList<ModifiedFieldDto>? Fields { get; init; }

    /// <summary>A note on the approval.</summary>
    public string? Notes { get; init; }

    /// <summary>Why the review is approved although a rule fails. Needs the permission Review.Override.</summary>
    public string? OverrideReason { get; init; }

    /// <summary>Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</summary>
    public Guid? CorrelationId { get; init; }
}

/// <summary>The rejection of a review.</summary>
public sealed record RejectReview
{
    /// <summary>Why the document is rejected.</summary>
    public string? Reason { get; init; }

    /// <summary>A note on the rejection.</summary>
    public string? Notes { get; init; }

    /// <summary>The RowVersion from the last answer. It shows that nobody changed the review in between.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The SessionId from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>The LockGeneration from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public long? LockGeneration { get; init; }

    /// <summary>Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</summary>
    public Guid? CorrelationId { get; init; }
}

/// <summary>The schema for a document that Bold IDP could not match.</summary>
public sealed record ChooseReviewSchema
{
    /// <summary>The name of the schema.</summary>
    public string? SchemaName { get; init; }

    /// <summary>The RowVersion from the last answer. It shows that nobody changed the review in between.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The SessionId from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>The LockGeneration from <see cref="IBoldIdpReviews.LockAsync"/>.</summary>
    public long? LockGeneration { get; init; }

    /// <summary>Your ID for this change. When a call is repeated with the same ID, the change is not made twice.</summary>
    public Guid? CorrelationId { get; init; }
}

/// <summary>Which documents to list. Every value is optional.</summary>
public sealed record DocumentFilter
{
    /// <summary>The page, starting at 1. Without a page and a page size, all documents are returned.</summary>
    public int? Page { get; init; }

    /// <summary>How many documents on a page, at most 200.</summary>
    public int? PageSize { get; init; }

    /// <summary>Text to look for, for example in the file name.</summary>
    public string? Search { get; init; }

    /// <summary>Only documents with this status.</summary>
    public string? Status { get; init; }

    /// <summary>Only documents of this type.</summary>
    public string? DocumentType { get; init; }

    /// <summary>Only documents of this schema.</summary>
    public string? Schema { get; init; }

    /// <summary>Only documents in this step of the processing.</summary>
    public string? Stage { get; init; }

    /// <summary>Only documents from this source.</summary>
    public string? Source { get; init; }

    /// <summary>Only documents assigned to this user ID.</summary>
    public string? AssignedTo { get; init; }

    /// <summary>Only documents with at least this confidence, from 0 to 100.</summary>
    public double? Confidence { get; init; }

    /// <summary>Only documents uploaded from this time on.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only documents uploaded up to this time.</summary>
    public DateTimeOffset? To { get; init; }
}

/// <summary>Which page of the documents to show, and which documents. Type, schema and source are compared as whole values.</summary>
public sealed record RepositoryFilter
{
    /// <summary>The page, starting at 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>How many documents on a page, at most 200.</summary>
    public int PageSize { get; init; } = 10;

    /// <summary>Processing, ReviewRequired, InReview, Completed, Rejected or Failed. Any other value shows all.</summary>
    public string? Status { get; init; }

    /// <summary>Part of the file name, ID, type, schema or uploader.</summary>
    public string? Search { get; init; }

    /// <summary>Only documents of this type.</summary>
    public string? DocumentType { get; init; }

    /// <summary>Only documents of this schema, by its name.</summary>
    public string? Schema { get; init; }

    /// <summary>Only documents from this source.</summary>
    public string? Source { get; init; }

    /// <summary>"auto" or "reviewed": only documents approved that way.</summary>
    public string? Approval { get; init; }
}

/// <summary>One page of documents.</summary>
/// <param name="Items">The documents of this page.</param>
/// <param name="TotalCount">How many documents match in all.</param>
public sealed record DocumentPage(IReadOnlyCollection<DocumentInboxItemDto> Items, int TotalCount);

/// <summary>The file of a document.</summary>
/// <param name="FileName">The name to show or to save it under.</param>
/// <param name="ContentType">For example <c>application/pdf</c>.</param>
/// <param name="Content">The bytes. Dispose it when you have read them.</param>
public sealed record DocumentFile(string FileName, string ContentType, Stream Content);

/// <summary>Which events of a history to return. Every value is optional.</summary>
public sealed record HistoryFilter
{
    /// <summary>Only events of this category, for example <c>Review</c>.</summary>
    public string? Category { get; init; }

    /// <summary>Only events of this user.</summary>
    public string? PerformedBy { get; init; }

    /// <summary>Only this kind of event.</summary>
    public string? EventType { get; init; }

    /// <summary>Only events from this time on.</summary>
    public DateTime? From { get; init; }

    /// <summary>Only events up to this time.</summary>
    public DateTime? To { get; init; }
}

/// <summary>An export that was started.</summary>
/// <param name="ExportId">The export. Ask <see cref="IBoldIdpExports.GetAsync"/> how far it is.</param>
/// <param name="Status">Its status now.</param>
public sealed record ExportStarted(Guid ExportId, string Status);
