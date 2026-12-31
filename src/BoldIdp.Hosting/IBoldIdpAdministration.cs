using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Contracts.Monitoring;

namespace BoldIdp.Hosting;

/// <summary>The users that Bold IDP keeps. Only when Bold IDP signs users in; otherwise every method throws <see cref="BoldIdpNotAvailableException"/>.</summary>
public interface IBoldIdpUsers
{
    /// <summary>All users. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<UserDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One user. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    Task<UserDto> GetAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>The schemas a role can be limited to. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<SchemaOption>> ListSchemaOptionsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Adds a user and sends an invitation by email, when email is set up. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The name, email address and roles.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<UserDto> CreateAsync(BoldIdpCaller caller, CreateUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>Changes the name, email address, roles or status of a user. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="request">All values, also the unchanged ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">It would lock out the caller or the last administrator, or the state of the user does not allow it.</exception>
    Task<UserDto> UpdateAsync(BoldIdpCaller caller, Guid userId, UpdateUserRequest request, CancellationToken cancellationToken = default);

    /// <summary>Signs a user out and refuses new sign-ins. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">It would lock out the caller or the last administrator, or the state of the user does not allow it.</exception>
    Task<UserDto> DisableAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Lets a disabled user sign in again. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">It would lock out the caller or the last administrator, or the state of the user does not allow it.</exception>
    Task<UserDto> EnableAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Sends a new invitation. The old one stops working. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">The user already accepted an invitation.</exception>
    Task<UserDto> ResendInvitationAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Makes a new invitation link to pass on yourself. The old one stops working. The link starts with the address in <c>Settings["App:PublicUrl"]</c>. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">The user already accepted an invitation.</exception>
    Task<InvitationLinkDto> CreateInvitationLinkAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Sends a link for a new password. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">The user is not active.</exception>
    Task<PasswordResetSentDto> SendPasswordResetAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Makes a link for a new password to pass on yourself. The link starts with the address in <c>Settings["App:PublicUrl"]</c>. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">The user is not active.</exception>
    Task<InvitationLinkDto> CreatePasswordResetLinkAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a user. Permission: Admin.Users.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="userId">The user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such user.</exception>
    /// <exception cref="BoldIdpConflictException">It would lock out the caller or the last administrator, or the state of the user does not allow it.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>The AI service that helps to recognise documents and read fields.</summary>
public interface IBoldIdpAi
{
    /// <summary>The AI settings. The key is never returned, only whether there is one. Permission: Admin.Ai.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<AiSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Saves the AI settings. The key is never returned, only whether there is one. Permission: Admin.Ai.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings. A key left empty stays as it is.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<AiSettingsDto> SaveSettingsAsync(BoldIdpCaller caller, SaveAiSettingsRequest request, CancellationToken cancellationToken = default);

    /// <summary>Tries the settings with one short question, without saving them. A failed test is an answer, not an error. Permission: Admin.Ai.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings. A key left empty stays as it is.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<AiConnectionTestResponse> TestSettingsAsync(BoldIdpCaller caller, SaveAiSettingsRequest request, CancellationToken cancellationToken = default);

    /// <summary>How many calls and tokens were used on each day. Permission: Admin.Ai.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<AiUsageDto>> GetUsageAsync(BoldIdpCaller caller, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default);
}

/// <summary>Numbers and errors for a dashboard.</summary>
public interface IBoldIdpMonitoring
{
    /// <summary>The main numbers of a period, compared with the one before. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="range">The period, for example <c>7d</c> or <c>30d</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The period or another value is unknown.</exception>
    Task<AnalyticsSummaryDto> GetSummaryAsync(BoldIdpCaller caller, string? range = null, CancellationToken cancellationToken = default);

    /// <summary>One number over time, for a chart. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="metric"><c>documents</c>, <c>stp</c>, <c>throughput</c>, <c>queue</c> or <c>duration</c>.</param>
    /// <param name="range">The period, for example <c>7d</c> or <c>30d</c>.</param>
    /// <param name="interval">The width of a step, for example <c>day</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The period or another value is unknown.</exception>
    Task<TimeseriesDto> GetTimeseriesAsync(BoldIdpCaller caller, string? metric = null, string? range = null, string? interval = null, CancellationToken cancellationToken = default);

    /// <summary>The fields that people correct most often. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="range">The period, for example <c>7d</c> or <c>30d</c>.</param>
    /// <param name="top">How many fields.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The period or another value is unknown.</exception>
    Task<IReadOnlyList<FieldCorrectionDto>> GetCorrectionsAsync(BoldIdpCaller caller, string? range = null, int? top = null, CancellationToken cancellationToken = default);

    /// <summary>How many documents came from each kind of source. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="range">The period, for example <c>7d</c> or <c>30d</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The period or another value is unknown.</exception>
    Task<IReadOnlyList<SourceShareDto>> GetSourceSharesAsync(BoldIdpCaller caller, string? range = null, CancellationToken cancellationToken = default);

    /// <summary>How many documents are at each step now. Needs a signed-in caller.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<PipelineStageCountDto>> GetPipelineAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>What is running and what needs attention. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<MonitorOverviewDto> GetOverviewAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>How well each schema works. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<SchemaHealthDto>> GetSchemaHealthAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The errors of processing and export, newest first. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="filter">Which errors. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A filter value is unknown.</exception>
    Task<ErrorLogPageDto> GetErrorsAsync(BoldIdpCaller caller, ErrorFilter? filter = null, CancellationToken cancellationToken = default);

    /// <summary>The same errors as a CSV file, up to 10,000 lines. Page and PageSize are not used. Permission: Analytics.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="filter">Which errors. Leave it out for all.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A filter value is unknown.</exception>
    Task<ErrorFile> ExportErrorsAsync(BoldIdpCaller caller, ErrorFilter? filter = null, CancellationToken cancellationToken = default);
}

/// <summary>Who changed users, schemas, sources and settings.</summary>
public interface IBoldIdpAdminAudit
{
    /// <summary>What administrators did, newest first. Permission: Admin.Audit.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="category">Only this area, for example <c>Users</c>.</param>
    /// <param name="page">The page, starting at 1.</param>
    /// <param name="pageSize">How many on a page.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<AuditEventPageDto> ListAsync(BoldIdpCaller caller, string? category = null, int page = 1, int pageSize = AdminAuditQueryService.DefaultPageSize, CancellationToken cancellationToken = default);
}

/// <summary>Whether Bold IDP is ready to work.</summary>
public interface IBoldIdpHealth
{
    /// <summary>Checks the database, the file storage, the processing and the Syncfusion licence. No caller is needed, so do not show the details to everyone.</summary>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<BoldIdpHealth> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>Which errors to list.</summary>
public sealed record ErrorFilter
{
    /// <summary>Text to look for.</summary>
    public string? Search { get; init; }

    /// <summary>Only errors of this level, for example <c>Error</c>.</summary>
    public string? Level { get; init; }

    /// <summary>Only errors with documents of this schema.</summary>
    public string? Schema { get; init; }

    /// <summary>Only from this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only up to this time.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>The page, starting at 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>How many on a page.</summary>
    public int PageSize { get; init; } = 25;
}

/// <summary>Errors as a file.</summary>
/// <param name="Csv">The text of the file.</param>
/// <param name="Total">How many errors match.</param>
/// <param name="Truncated">True when there are more than the file holds.</param>
public sealed record ErrorFile(string Csv, int Total, bool Truncated);

/// <summary>Whether Bold IDP is ready.</summary>
/// <param name="Status"><c>Healthy</c>, <c>Degraded</c> (it works, but something needs attention) or <c>Unhealthy</c>.</param>
/// <param name="Checks">The result of each check.</param>
public sealed record BoldIdpHealth(string Status, IReadOnlyList<BoldIdpHealthCheck> Checks);

/// <summary>One check.</summary>
/// <param name="Name">What was checked.</param>
/// <param name="Status">The same values as in <see cref="BoldIdpHealth"/>.</param>
/// <param name="Description">What was found.</param>
public sealed record BoldIdpHealthCheck(string Name, string Status, string? Description);
