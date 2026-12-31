using System.Runtime.CompilerServices;
using System.Security.Claims;
using BoldIdp.Application;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Reviews.Assignment;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Decisions;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Contracts.Documents;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Hosting;

internal sealed class BoldIdpClient(BoldIdpRuntime runtime) : IBoldIdpClient
{
    public IBoldIdpDocuments Documents { get; } = new DocumentsGroup(runtime);

    public IBoldIdpReviews Reviews { get; } = new ReviewsGroup(runtime);

    public IBoldIdpExports Exports { get; } = new ExportsGroup(runtime);

    public IBoldIdpDestinations Destinations { get; } = new DestinationsGroup(runtime);

    public IBoldIdpEnvironmentVariables EnvironmentVariables { get; } = new EnvironmentVariablesGroup(runtime);

    public IBoldIdpEmailSources EmailSources { get; } = new EmailSourcesGroup(runtime);

    public IBoldIdpSftpSources SftpSources { get; } = new SftpSourcesGroup(runtime);

    public IBoldIdpFolderSources FolderSources { get; } = new FolderSourcesGroup(runtime);

    public IBoldIdpApiSources ApiSources { get; } = new ApiSourcesGroup(runtime);

    public IBoldIdpOtherSources OtherSources { get; } = new OtherSourcesGroup(runtime);

    public IBoldIdpSchemas Schemas { get; } = new SchemasGroup(runtime);

    public IBoldIdpAi Ai { get; } = new AiGroup(runtime);

    public IBoldIdpMonitoring Monitoring { get; } = new MonitoringGroup(runtime);

    public IBoldIdpAdminAudit AdminAudit { get; } = new AdminAuditGroup(runtime);

    public IBoldIdpHealth Health { get; } = new HealthGroup(runtime);

    public IBoldIdpUsers Users { get; } = new UsersGroup(runtime);

    public IBoldIdpAuth Auth { get; } = new AuthGroup(runtime);
}

/// <summary>Sends each method through the checks of <see cref="BoldIdpRuntime.RunAsync"/>, under its own name.</summary>
internal abstract class Group(BoldIdpRuntime runtime, string name)
{
    protected BoldIdpRuntime Runtime { get; } = runtime;

    protected Task<T> RunAsync<T>(BoldIdpCaller? caller, Func<Call, Task<T>> action, CancellationToken cancellationToken, [CallerMemberName] string method = "") =>
        Runtime.RunAsync(name, method, caller, action, cancellationToken);

    protected static Task<T> SendAsync<T>(Call call, IRequest<T> request) =>
        call.Services.GetRequiredService<IMediator>().Send(request, call.CancellationToken);

    protected static ReviewRequestContext Who(Call call) => call.Services.GetRequiredService<IReviewPrincipalResolver>().Resolve(call.Principal);

    /// <summary>The name written next to a change.</summary>
    protected static string UserName(Call call) => call.Principal.FindFirstValue(ClaimTypes.Name)!;

    /// <summary>Who is written into the record of administrator actions.</summary>
    protected static AdminActor Actor(Call call) => new(Who(call).UserId, UserName(call));

    protected static T Given<T>(T request) where T : class => request ?? throw new ArgumentNullException(nameof(request));

    protected static BoldIdpValidationException Invalid(string field, string message) => new(message, [new BoldIdpFieldError(field, message)]);
}

internal sealed class ReviewsGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Reviews)), IBoldIdpReviews
{
    public Task<ReviewQueueResponse> ListAsync(BoldIdpCaller caller, ReviewFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            var f = filter ?? new ReviewFilter();
            return SendAsync(call, new GetReviewQueueQuery(who.TenantId, who.UserId, f.Page, f.PageSize, f.Status, f.Reason, f.AssignedTo, f.Search, f.UpdatedFrom, f.UpdatedTo, f.SortBy, f.SortDirection));
        }, cancellationToken);

    public Task<ReviewWorkspaceResponse> GetAsync(BoldIdpCaller caller, Guid reviewId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new GetReviewWorkspaceQuery(who.TenantId, who.UserId, reviewId));
        }, cancellationToken);

    public Task<ReviewLockResponse> LockAsync(BoldIdpCaller caller, Guid reviewId, Guid? sessionId = null, long? lockGeneration = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new AcquireReviewLockCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), SessionId: sessionId, LockGeneration: lockGeneration, NewSession: true));
        }, cancellationToken);

    public Task<HeartbeatReviewLockResponse> KeepLockAsync(BoldIdpCaller caller, Guid reviewId, Guid sessionId, long lockGeneration, bool userActive = true, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new HeartbeatReviewLockCommand(who.TenantId, who.RequireUserId(), reviewId, sessionId, lockGeneration, userActive));
        }, cancellationToken);

    public Task UnlockAsync(BoldIdpCaller caller, Guid reviewId, Guid? sessionId = null, string? reason = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            if (reason is not null && !ReviewUnlockReasons.Allowed.Contains(reason)) throw Invalid(nameof(reason), "Reason must be one of exit, logout, pageClose, admin.");
            var who = Who(call);
            return SendAsync(call, new ReleaseReviewLockCommand(who.TenantId, who.RequireUserId(), reviewId, who.Permissions.Contains(ReviewPermissions.ForceUnlock), sessionId, reason));
        }, cancellationToken);

    public Task<SaveReviewDraftResponse> SaveDraftAsync(BoldIdpCaller caller, Guid reviewId, SaveReviewDraft draft, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            ArgumentNullException.ThrowIfNull(draft);
            var who = Who(call);
            return SendAsync(call, new SaveReviewDraftCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), draft.Fields, draft.Notes, draft.RowVersion,
                draft.CorrelationId, draft.RowOperations, draft.SessionId, draft.LockGeneration));
        }, cancellationToken);

    public Task<ApproveReviewResponse> ApproveAsync(BoldIdpCaller caller, Guid reviewId, ApproveReview approval, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            ArgumentNullException.ThrowIfNull(approval);
            var who = Who(call);
            return SendAsync(call, new ApproveReviewCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), approval.Fields, approval.Notes, approval.RowVersion,
                approval.CorrelationId, approval.OverrideReason, who.Permissions.Contains(ReviewPermissions.Override), approval.SessionId, approval.LockGeneration));
        }, cancellationToken);

    public Task<ReviewStatsResponse> GetStatsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new GetReviewStatsQuery(who.TenantId));
        }, cancellationToken);

    public Task<ReviewAuditResponse> GetAuditAsync(BoldIdpCaller caller, Guid reviewId, int page = 1, int pageSize = 10, string? eventType = null, string? fieldId = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new GetReviewAuditQuery(who.TenantId, reviewId, page, pageSize, eventType, fieldId));
        }, cancellationToken);

    public Task<IReadOnlyList<DocumentHistoryEventDto>> GetHistoryAsync(BoldIdpCaller caller, Guid reviewId, HistoryFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new GetReviewHistoryQuery(who.TenantId, reviewId, filter?.Category, filter?.PerformedBy, filter?.EventType, filter?.From, filter?.To));
        }, cancellationToken);

    public Task<ReviewAuditExportResult> ExportAuditAsync(BoldIdpCaller caller, Guid reviewId, string format, string? eventType = null, string? fieldId = null, string? from = null, string? to = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new ExportReviewAuditQuery(who.TenantId, reviewId, format, eventType, fieldId, from, to));
        }, cancellationToken);

    public Task<ReviewWorkspaceValidationDto?> ValidateAsync(BoldIdpCaller caller, Guid reviewId, IReadOnlyList<ModifiedFieldDto> fields, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new ValidateReviewQuery(Who(call).TenantId, reviewId, fields)), cancellationToken);

    public Task<ChooseReviewSchemaResponse> ChooseSchemaAsync(BoldIdpCaller caller, Guid reviewId, ChooseReviewSchema choice, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            ArgumentNullException.ThrowIfNull(choice);
            var who = Who(call);
            return SendAsync(call, new ChooseReviewSchemaCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), choice.SchemaName, choice.RowVersion,
                choice.CorrelationId, choice.SessionId, choice.LockGeneration));
        }, cancellationToken);

    public Task<RejectReviewResponse> RejectAsync(BoldIdpCaller caller, Guid reviewId, RejectReview rejection, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            ArgumentNullException.ThrowIfNull(rejection);
            var who = Who(call);
            return SendAsync(call, new RejectReviewCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), rejection.Reason, rejection.Notes, rejection.RowVersion,
                rejection.CorrelationId, rejection.SessionId, rejection.LockGeneration));
        }, cancellationToken);

    public Task<IReadOnlyList<AssignableReviewerDto>> ListReviewersAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new GetAssignableReviewersQuery(who.TenantId));
        }, cancellationToken);

    public Task<AssignReviewResponse> AssignAsync(BoldIdpCaller caller, Guid reviewId, Guid reviewerId, string? rowVersion, string? notes = null, Guid? correlationId = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new AssignReviewCommand(who.TenantId, who.RequireUserId(), reviewId, reviewerId, notes, rowVersion, correlationId));
        }, cancellationToken);

    public Task<ReassignReviewResponse> ReassignAsync(BoldIdpCaller caller, Guid reviewId, Guid reviewerId, string reason, string? rowVersion, string? notes = null, Guid? correlationId = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var who = Who(call);
            return SendAsync(call, new ReassignReviewCommand(who.TenantId, who.RequireUserId(), reviewId, CanManage(who), reviewerId, reason, notes, rowVersion, correlationId));
        }, cancellationToken);

    private static bool CanManage(ReviewRequestContext who) => who.Permissions.Contains(ReviewPermissions.Manage);
}

internal sealed class ExportsGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Exports)), IBoldIdpExports
{
    public Task<ExportListResponse> ListAsync(BoldIdpCaller caller, Guid? documentId = null, string? status = null, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            try
            {
                return await call.Services.GetRequiredService<ExportQueryService>().ListAsync(page, pageSize, status, documentId, call.CancellationToken);
            }
            catch (ArgumentException ex)
            {
                throw Invalid(nameof(status), ex.Message);
            }
        }, cancellationToken);

    public Task<ExportDetails> GetAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ExportQueryService>().GetAsync(exportId, call.CancellationToken), cancellationToken);

    public Task<ExportHistoryResponse> GetHistoryAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ExportQueryService>().GetHistoryAsync(exportId, call.CancellationToken), cancellationToken);

    public Task<ExportAttemptsResponse> GetAttemptsAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ExportQueryService>().GetAttemptsAsync(exportId, call.CancellationToken), cancellationToken);

    public Task<DocumentExportStatusResponse> GetDocumentStatusAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ExportQueryService>().GetDocumentExportStatusAsync(documentId, call.CancellationToken), cancellationToken);

    public Task<ExportMonitoringSnapshot> GetMonitoringAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ExportMonitor>().GetAsync(call.CancellationToken), cancellationToken);

    public Task<ExportStarted> ExportDocumentAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            // As in the server: also "not found" for a document outside the caller's schemas.
            _ = await call.Services.GetRequiredService<ExportQueryService>().GetDocumentExportStatusAsync(documentId, call.CancellationToken);
            var job = await call.Services.GetRequiredService<ManualRetryService>().ExportDocumentAsync(documentId, Who(call).UserId?.ToString(), call.CancellationToken);
            return new ExportStarted(job.Id, job.Status.ToString());
        }, cancellationToken);

    public Task<ManualRetryResult> RetryAsync(BoldIdpCaller caller, Guid exportId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ManualRetryService>().RetryAsync(exportId, Who(call).UserId?.ToString(), call.CancellationToken), cancellationToken);
}

internal sealed class AuthGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Auth)), IBoldIdpAuth
{
    public Task<LoginResponse> LoginAsync(string email, string password, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            return call.Services.GetRequiredService<AuthService>().LoginAsync(new LoginRequest { Email = email, Password = password }, call.CancellationToken);
        }, cancellationToken);

    public Task LogoutAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await call.Services.GetRequiredService<AuthService>().LogoutAsync(Guid.Parse(call.Principal.FindFirstValue(CallerPrincipal.SessionIdClaim)!), call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<SessionResponse> GetSessionAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<AuthService>().GetSessionAsync(Who(call).RequireUserId(), call.CancellationToken), cancellationToken);

    public Task<InvitationInfoDto> InspectInvitationAsync(string token, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            return call.Services.GetRequiredService<AuthService>().InspectInvitationAsync(token, call.CancellationToken);
        }, cancellationToken);

    public Task<AcceptInvitationResponse> AcceptInvitationAsync(string token, string password, string confirmPassword, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            return call.Services.GetRequiredService<AuthService>().AcceptInvitationAsync(new AcceptInvitationRequest { Token = token, Password = password, ConfirmPassword = confirmPassword }, call.CancellationToken);
        }, cancellationToken);

    public Task RequestPasswordResetAsync(string email, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, async call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            await call.Services.GetRequiredService<PasswordResetService>().RequestAsync(email, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<PasswordResetInfoDto> InspectPasswordResetAsync(string token, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            return call.Services.GetRequiredService<PasswordResetService>().InspectAsync(token, call.CancellationToken);
        }, cancellationToken);

    public Task<ResetPasswordResponse> ResetPasswordAsync(string token, string password, string confirmPassword, string clientIpAddress, CancellationToken cancellationToken = default) =>
        RunAsync(null, call =>
        {
            Runtime.CountSignInAttempt(clientIpAddress);
            return call.Services.GetRequiredService<PasswordResetService>().ResetAsync(new ResetPasswordRequest { Token = token, Password = password, ConfirmPassword = confirmPassword }, call.CancellationToken);
        }, cancellationToken);
}
