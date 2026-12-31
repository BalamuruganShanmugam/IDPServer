using BoldIdp.Application;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.Integrations;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Hosting;

internal sealed class EmailSourcesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.EmailSources)), IBoldIdpEmailSources
{
    public Task<EmailIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call =>
        {
            var signIn = SignIn(call);
            return Task.FromResult(new EmailIntakeSettingsDto(signIn.IsLive ? EmailIntakeOptions.LiveMode : EmailIntakeOptions.FakeMode, signIn.ProviderStatus(), signIn.ReadOnlyProviders()));
        }, cancellationToken);

    public Task<OAuthStartResult> StartSignInAsync(BoldIdpCaller caller, string provider, string appAddress, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(SignIn(call).Start(provider, appAddress, PublicUrl.AllowedOrigins(call.Services.GetRequiredService<IConfiguration>()))), cancellationToken);

    public Task<MailboxSignIn> FinishSignInAsync(string provider, string? code, string? state, string? error = null, string? errorDescription = null, CancellationToken cancellationToken = default) =>
        RunAsync(null, async call =>
        {
            var (result, origin) = await SignIn(call).HandleCallbackAsync(provider, code, state, error, errorDescription, call.CancellationToken);
            return new MailboxSignIn(result, origin);
        }, cancellationToken);

    public Task<OAuthSignInResult> GetSignInResultAsync(BoldIdpCaller caller, string state, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(SignIn(call).GetResult(state) ?? throw new BoldIdpNotFoundException("The sign-in expired or is unknown.")), cancellationToken);

    public Task<IReadOnlyList<EmailSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<EmailSourceDto>>(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> CreateAsync(BoldIdpCaller caller, EmailSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, EmailSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(sourceId, Given(request), call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(sourceId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<EmailSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PauseAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ResumeAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PollNowAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<EmailSourceDto> ReconnectAsync(BoldIdpCaller caller, Guid sourceId, string? account = null, Guid? connectionId = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ReconnectAsync(sourceId, account, connectionId, call.CancellationToken), cancellationToken);

    public Task<EmailConnectionTestResultDto> TestAsync(BoldIdpCaller caller, EmailSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<string>> ListFoldersAsync(BoldIdpCaller caller, string type, string? account = null, Guid? connectionId = null, string? mailbox = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            try
            {
                return await Service(call).ListFoldersAsync(type, account, connectionId, mailbox, call.CancellationToken);
            }
            catch (Exception e) when (e is MailboxAuthenticationException or MailboxAccessException or MailboxTransientException)
            {
                throw Invalid(nameof(mailbox), e.Message);
            }
        }, cancellationToken);

    public Task<EmailActivityPageDto> ListActivityAsync(BoldIdpCaller caller, Guid? sourceId = null, int page = 1, int pageSize = 50, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ListActivityAsync(sourceId, page, pageSize, call.CancellationToken), cancellationToken);

    private static EmailSourceService Service(Call call) => call.Services.GetRequiredService<EmailSourceService>();

    private static MailboxOAuthService SignIn(Call call) => call.Services.GetRequiredService<MailboxOAuthService>();
}

internal sealed class SftpSourcesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.SftpSources)), IBoldIdpSftpSources
{
    public Task<SftpIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(Service(call).GetSettings()), cancellationToken);

    public Task<IReadOnlyList<SftpSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<SftpSourceDto>>(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<SftpSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<SftpSourceDto> CreateAsync(BoldIdpCaller caller, SftpSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<SftpSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, SftpSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(sourceId, Given(request), call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(sourceId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<SftpSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PauseAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<SftpSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ResumeAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<SftpSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PollNowAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<SftpTestResultDto> TestAsync(BoldIdpCaller caller, SftpSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(Given(request), call.CancellationToken), cancellationToken);

    private static SftpSourceService Service(Call call) => call.Services.GetRequiredService<SftpSourceService>();
}

internal sealed class FolderSourcesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.FolderSources)), IBoldIdpFolderSources
{
    public Task<FolderIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(Service(call).GetSettings()), cancellationToken);

    public Task<IReadOnlyList<FolderSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<FolderSourceDto>>(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<FolderSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<FolderSourceDto> CreateAsync(BoldIdpCaller caller, FolderSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<FolderSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, FolderSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(sourceId, Given(request), call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(sourceId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<FolderSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PauseAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<FolderSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ResumeAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<FolderSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CheckAgainAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<FolderTestResultDto> TestAsync(BoldIdpCaller caller, FolderSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<FolderBrowseDto> BrowseAsync(BoldIdpCaller caller, string? path = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(Service(call).Browse(path)), cancellationToken);

    private static FolderSourceService Service(Call call) => call.Services.GetRequiredService<FolderSourceService>();
}

internal sealed class ApiSourcesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.ApiSources)), IBoldIdpApiSources
{
    public Task<ApiIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Task.FromResult(Service(call).GetSettings()), cancellationToken);

    public Task<IReadOnlyList<ApiSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<ApiSourceDto>>(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<ApiRequestDto>> ListRequestsAsync(BoldIdpCaller caller, Guid sourceId, int limit = 100, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<ApiRequestDto>>(caller, call => Service(call).ListRequestsAsync(sourceId, limit, call.CancellationToken), cancellationToken);

    public Task<ApiSourceCreatedDto> CreateAsync(BoldIdpCaller caller, CreateApiSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, UpdateApiSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(sourceId, Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiCredentialDto> EnableSigningAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).EnableSigningAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> DisableSigningAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).DisableSigningAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiCredentialDto> RegenerateKeyAsync(BoldIdpCaller caller, Guid sourceId, RegenerateCredentialRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).RegenerateApiKeyAsync(sourceId, Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> RevokePreviousKeyAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).RevokePreviousApiKeyAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiCredentialDto> RegenerateSigningSecretAsync(BoldIdpCaller caller, Guid sourceId, RegenerateCredentialRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).RegenerateHmacSecretAsync(sourceId, Given(request), Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> RevokePreviousSigningSecretAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).RevokePreviousHmacSecretAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> EnableAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).EnableAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task<ApiSourceDto> DisableAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).DisableAsync(sourceId, Actor(call), call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(sourceId, Actor(call), call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<InboundResult> ReceiveAsync(InboundUploadRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(null, call => call.Services.GetRequiredService<InboundUploadService>().UploadAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<InboundResult> GetReceivedStatusAsync(InboundStatusRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(null, call => call.Services.GetRequiredService<InboundUploadService>().GetStatusAsync(Given(request), call.CancellationToken), cancellationToken);

    private static ApiSourceService Service(Call call) => call.Services.GetRequiredService<ApiSourceService>();
}

internal sealed class OtherSourcesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.OtherSources)), IBoldIdpOtherSources
{
    public Task<IReadOnlyList<IntegrationSourceResponse>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<IntegrationSourceResponse>>(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<IntegrationSourceResponse>> ListByTypeAsync(BoldIdpCaller caller, string sourceType, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<IntegrationSourceResponse>>(caller, call => Service(call).ListByTypeAsync(sourceType, call.CancellationToken), cancellationToken);

    public Task<IntegrationSourceResponse> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(sourceId, call.CancellationToken), cancellationToken);

    public Task<IntegrationSourceResponse> CreateAsync(BoldIdpCaller caller, CreateIntegrationSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), UserName(call), call.CancellationToken), cancellationToken);

    public Task<IntegrationSourceResponse> UpdateAsync(BoldIdpCaller caller, Guid sourceId, UpdateIntegrationSourceRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            try
            {
                return await Service(call).UpdateAsync(sourceId, Given(request), UserName(call), call.CancellationToken);
            }
            catch (InvalidOperationException e) when (e.Message.StartsWith("Concurrency conflict", StringComparison.Ordinal))
            {
                // The databases report it this way; the server answers 500 (SG-31).
                throw new BoldIdpConflictException("Someone else changed the source first. Load it again.", e);
            }
        }, cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(sourceId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<TestIntegrationSourceResponse> TestAsync(BoldIdpCaller caller, Guid sourceId, TestIntegrationSourceRequest? request = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(sourceId, request, UserName(call), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<string>> ListTypesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<string>>(caller, call => Task.FromResult<IReadOnlyList<string>>(Enum.GetNames<IntegrationSourceType>()), cancellationToken);

    public Task<IReadOnlyList<string>> ListSignInMethodsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<string>>(caller, call => Task.FromResult<IReadOnlyList<string>>(Enum.GetNames<AuthenticationMethod>()), cancellationToken);

    public Task<MailboxTestResult> TestMailboxAsync(BoldIdpCaller caller, EmailSourceConfig settings, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestMailboxAsync(Given(settings), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<MailboxFolder>> ListMailboxFoldersAsync(BoldIdpCaller caller, EmailSourceConfig settings, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<MailboxFolder>>(caller, call => Service(call).ListMailboxFoldersAsync(Given(settings), call.CancellationToken), cancellationToken);

    public Task<EmailSourceStateResponse> ActivateEmailAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ActivateEmailAsync(sourceId, UserName(call), call.CancellationToken), cancellationToken);

    public Task<EmailSourceStateResponse> PauseEmailAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).PauseEmailAsync(sourceId, UserName(call), call.CancellationToken), cancellationToken);

    public Task CheckEmailNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).RequestEmailRunAsync(sourceId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<IReadOnlyList<EmailIntakeRunDto>> ListEmailRunsAsync(BoldIdpCaller caller, Guid sourceId, int limit = 20, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<EmailIntakeRunDto>>(caller, call => Service(call).ListEmailRunsAsync(sourceId, limit, call.CancellationToken), cancellationToken);

    public Task<OneDriveConnectionResult> TestOneDriveAsync(BoldIdpCaller caller, OneDriveConnectionOptions options, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => OneDriveAsync(call, d => d.TestConnectionAsync(Given(options), call.CancellationToken)), cancellationToken);

    public Task<IReadOnlyList<OneDriveFileDto>> ListOneDriveFilesAsync(BoldIdpCaller caller, OneDriveFetchOptions options, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<OneDriveFileDto>>(caller, call => OneDriveAsync(call, d => d.FetchFilesAsync(Given(options), call.CancellationToken)), cancellationToken);

    private static IntegrationSourceService Service(Call call) => call.Services.GetRequiredService<IntegrationSourceService>();

    private static async Task<T> OneDriveAsync<T>(Call call, Func<IOneDriveService, Task<T>> action)
    {
        try
        {
            return await action(call.Services.GetRequiredService<IOneDriveService>());
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException)
        {
            // Microsoft refused the app's sign-in, not the caller's.
            throw Invalid("options", e.Message);
        }
    }
}
