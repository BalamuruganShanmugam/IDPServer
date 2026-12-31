using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Monitoring;
using BoldIdp.Contracts.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BoldIdp.Hosting;

internal sealed class UsersGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Users)), IBoldIdpUsers
{
    public Task<IReadOnlyList<UserDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<UserDto>>(caller, call => Service(call).ListAsync(Actor(call), call.CancellationToken), cancellationToken);

    public Task<UserDto> GetAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<SchemaOption>> ListSchemaOptionsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<SchemaOption>>(caller, call => Service(call).GetSchemaOptionsAsync(call.CancellationToken), cancellationToken);

    public Task<UserDto> CreateAsync(BoldIdpCaller caller, CreateUserRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<UserDto> UpdateAsync(BoldIdpCaller caller, Guid userId, UpdateUserRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(userId, Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<UserDto> DisableAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).DisableAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<UserDto> EnableAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).EnableAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<UserDto> ResendInvitationAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ResendInvitationAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<InvitationLinkDto> CreateInvitationLinkAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateInvitationLinkAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<PasswordResetSentDto> SendPasswordResetAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).SendPasswordResetAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<InvitationLinkDto> CreatePasswordResetLinkAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreatePasswordResetLinkAsync(userId, Actor(call), call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid userId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(userId, Actor(call), call.CancellationToken);
            return true;
        }, cancellationToken);

    private static UserAdministrationService Service(Call call) => call.Services.GetRequiredService<UserAdministrationService>();
}

internal sealed class AiGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Ai)), IBoldIdpAi
{
    public Task<AiSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(call.CancellationToken), cancellationToken);

    public Task<AiSettingsDto> SaveSettingsAsync(BoldIdpCaller caller, SaveAiSettingsRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).SaveAsync(Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<AiConnectionTestResponse> TestSettingsAsync(BoldIdpCaller caller, SaveAiSettingsRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<AiUsageDto>> GetUsageAsync(BoldIdpCaller caller, DateOnly? from = null, DateOnly? to = null, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<AiUsageDto>>(caller, call => call.Services.GetRequiredService<AiUsageService>().ListAsync(from, to, call.CancellationToken), cancellationToken);

    private static AiSettingsService Service(Call call) => call.Services.GetRequiredService<AiSettingsService>();
}

internal sealed class MonitoringGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Monitoring)), IBoldIdpMonitoring
{
    public Task<AnalyticsSummaryDto> GetSummaryAsync(BoldIdpCaller caller, string? range = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetAnalyticsSummaryQuery(Who(call).TenantId, range)), cancellationToken);

    public Task<TimeseriesDto> GetTimeseriesAsync(BoldIdpCaller caller, string? metric = null, string? range = null, string? interval = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetTimeseriesQuery(Who(call).TenantId, metric, range, interval)), cancellationToken);

    public Task<IReadOnlyList<FieldCorrectionDto>> GetCorrectionsAsync(BoldIdpCaller caller, string? range = null, int? top = null, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<FieldCorrectionDto>>(caller, call => SendAsync(call, new GetCorrectionsQuery(Who(call).TenantId, range, top)), cancellationToken);

    public Task<IReadOnlyList<SourceShareDto>> GetSourceSharesAsync(BoldIdpCaller caller, string? range = null, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<SourceShareDto>>(caller, call => SendAsync(call, new GetSourcesQuery(Who(call).TenantId, range)), cancellationToken);

    public Task<IReadOnlyList<PipelineStageCountDto>> GetPipelineAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<PipelineStageCountDto>>(caller, call => SendAsync(call, new GetPipelineQuery(Who(call).TenantId)), cancellationToken);

    public Task<MonitorOverviewDto> GetOverviewAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => SendAsync(call, new GetMonitorOverviewQuery(Who(call).TenantId)), cancellationToken);

    public Task<IReadOnlyList<SchemaHealthDto>> GetSchemaHealthAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<SchemaHealthDto>>(caller, call => SendAsync(call, new GetSchemaHealthQuery(Who(call).TenantId)), cancellationToken);

    public Task<ErrorLogPageDto> GetErrorsAsync(BoldIdpCaller caller, ErrorFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => (await ErrorsAsync(call, filter, csv: false)).Page, cancellationToken);

    public Task<ErrorFile> ExportErrorsAsync(BoldIdpCaller caller, ErrorFilter? filter = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var result = await ErrorsAsync(call, filter, csv: true);
            return new ErrorFile(result.Csv!, result.Page.Total, result.Truncated);
        }, cancellationToken);

    private static Task<ErrorLogResult> ErrorsAsync(Call call, ErrorFilter? filter, bool csv)
    {
        var f = filter ?? new ErrorFilter();
        return SendAsync(call, new GetErrorLogQuery(Who(call).TenantId, f.Search, f.Level, f.Schema, f.From, f.To, f.Page, f.PageSize, csv));
    }
}

internal sealed class AdminAuditGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.AdminAudit)), IBoldIdpAdminAudit
{
    public Task<AuditEventPageDto> ListAsync(BoldIdpCaller caller, string? category = null, int page = 1, int pageSize = AdminAuditQueryService.DefaultPageSize, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<AdminAuditQueryService>().ListAsync(category, page, pageSize, call.CancellationToken), cancellationToken);
}

internal sealed class HealthGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Health)), IBoldIdpHealth
{
    public Task<BoldIdpHealth> CheckAsync(CancellationToken cancellationToken = default) =>
        RunAsync(null, async call =>
        {
            var report = await call.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(call.CancellationToken);
            return new BoldIdpHealth(report.Status.ToString(), report.Entries.Select(e => new BoldIdpHealthCheck(e.Key, e.Value.Status.ToString(), e.Value.Description)).ToArray());
        }, cancellationToken);
}
