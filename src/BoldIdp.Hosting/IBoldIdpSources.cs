using BoldIdp.Application.Abstractions;
using BoldIdp.Application.ApiIntake;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Application.SftpIntake;

namespace BoldIdp.Hosting;

/// <summary>Documents that arrive in a Microsoft 365 or Gmail mailbox.</summary>
public interface IBoldIdpEmailSources
{
    /// <summary>Whether real mailboxes are used, and for which providers a sign-in is set up. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<EmailIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Starts the sign-in to a mailbox. Open the returned address in a new window. Afterwards Microsoft or Google opens the page <c>/api/v1/email-sources/oauth/{provider}/callback</c> of your app, under the address in <c>Settings["App:PublicUrl"]</c>. That page calls <see cref="FinishSignInAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="provider"><c>microsoft</c> or <c>google</c>.</param>
    /// <param name="appAddress">The address your app runs at, for example <c>https://app.example.com</c>. It must be the one in <c>Settings["App:PublicUrl"]</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The sign-in is not set up, or the address is not allowed.</exception>
    Task<OAuthStartResult> StartSignInAsync(BoldIdpCaller caller, string provider, string appAddress, CancellationToken cancellationToken = default);

    /// <summary>Ends the sign-in to a mailbox. Your callback page passes on the values from its address. No caller is needed: the state names the sign-in that was started, and works once.</summary>
    /// <param name="provider">The provider in the address of the page.</param>
    /// <param name="code">The value <c>code</c>.</param>
    /// <param name="state">The value <c>state</c>.</param>
    /// <param name="error">The value <c>error</c>, when the user refused.</param>
    /// <param name="errorDescription">The value <c>error_description</c>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<MailboxSignIn> FinishSignInAsync(string provider, string? code, string? state, string? error = null, string? errorDescription = null, CancellationToken cancellationToken = default);

    /// <summary>How far a started sign-in is. When it is done, the answer holds the ConnectionId and Account for the email source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="state">The State from <see cref="StartSignInAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">The sign-in is unknown, or it started more than 10 minutes ago.</exception>
    Task<OAuthSignInResult> GetSignInResultAsync(BoldIdpCaller caller, string state, CancellationToken cancellationToken = default);

    /// <summary>All email sources. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<EmailSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One email source. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<EmailSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Adds an email source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<EmailSourceDto> CreateAsync(BoldIdpCaller caller, EmailSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Replaces the settings of the email source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="request">All settings, also the unchanged ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<EmailSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, EmailSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes the email source. Documents that already came in stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Stops looking for new documents until <see cref="ResumeAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<EmailSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents again. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<EmailSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents within a few seconds, instead of at the next time. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<EmailSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Uses a new sign-in, after the old one stopped working. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The email source.</param>
    /// <param name="account">The mailbox that signed in.</param>
    /// <param name="connectionId">The ConnectionId from <see cref="GetSignInResultAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<EmailSourceDto> ReconnectAsync(BoldIdpCaller caller, Guid sourceId, string? account = null, Guid? connectionId = null, CancellationToken cancellationToken = default);

    /// <summary>Checks the sign-in, the mailbox and the folders before the source is saved. A failed test is an answer, not an error. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings to test.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<EmailConnectionTestResultDto> TestAsync(BoldIdpCaller caller, EmailSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>The folders of a Microsoft 365 mailbox, or the labels of a Gmail one. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="type"><c>Microsoft365</c> or <c>Gmail</c>.</param>
    /// <param name="account">The mailbox that signed in.</param>
    /// <param name="connectionId">The ConnectionId of the sign-in.</param>
    /// <param name="mailbox">Another mailbox the account may open, for example a shared one.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The type is unknown, or the mailbox cannot be opened.</exception>
    Task<IReadOnlyList<string>> ListFoldersAsync(BoldIdpCaller caller, string type, string? account = null, Guid? connectionId = null, string? mailbox = null, CancellationToken cancellationToken = default);

    /// <summary>What came in from email, folder and SFTP sources, newest first. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">Only this source.</param>
    /// <param name="page">The page, starting at 1.</param>
    /// <param name="pageSize">How many on a page, at most 100.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<EmailActivityPageDto> ListActivityAsync(BoldIdpCaller caller, Guid? sourceId = null, int page = 1, int pageSize = 50, CancellationToken cancellationToken = default);
}

/// <summary>Documents that are fetched from a folder of an SFTP server.</summary>
public interface IBoldIdpSftpSources
{
    /// <summary>Which files are accepted, and how large they may be. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<SftpIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>All SFTP sources. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<SftpSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One SFTP source. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    Task<SftpSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Adds a SFTP source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<SftpSourceDto> CreateAsync(BoldIdpCaller caller, SftpSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Replaces the settings of the SFTP source. A password or key left empty stays as it is. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="request">All settings, also the unchanged ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<SftpSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, SftpSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes the SFTP source. Documents that already came in stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Stops looking for new documents until <see cref="ResumeAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    Task<SftpSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents again. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    Task<SftpSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents within a few seconds, instead of at the next time. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The SFTP source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such SFTP source.</exception>
    Task<SftpSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Checks the server, the sign-in and the folders before the source is saved. A failed test is an answer, not an error. For a new server the answer holds the key a person must accept. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings to test. With an Id, a password or key left empty is the saved one.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<SftpTestResultDto> TestAsync(BoldIdpCaller caller, SftpSourceRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Documents that are put into a folder on the computer your app runs on.</summary>
public interface IBoldIdpFolderSources
{
    /// <summary>Which folders may be used, and which files are accepted. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<FolderIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>All folder sources. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<FolderSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One folder source. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    Task<FolderSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Adds a folder source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<FolderSourceDto> CreateAsync(BoldIdpCaller caller, FolderSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Replaces the settings of the folder source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="request">All settings, also the unchanged ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<FolderSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, FolderSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes the folder source. Documents that already came in stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Stops looking for new documents until <see cref="ResumeAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    Task<FolderSourceDto> PauseAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents again. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    Task<FolderSourceDto> ResumeAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new documents within a few seconds, instead of at the next time. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The folder source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such folder source.</exception>
    Task<FolderSourceDto> CheckNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Checks whether the folder can be read and changed, before the source is saved. A failed test is an answer, not an error. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings to test.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<FolderTestResultDto> TestAsync(BoldIdpCaller caller, FolderSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>The folders inside a folder, so that a user can choose one. Only the folders allowed in the settings can be opened. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="path">The folder to open. Leave it out for the allowed ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The folder is not allowed.</exception>
    Task<FolderBrowseDto> BrowseAsync(BoldIdpCaller caller, string? path = null, CancellationToken cancellationToken = default);
}

/// <summary>Documents that other systems send to an address of your app.</summary>
public interface IBoldIdpApiSources
{
    /// <summary>The limits for documents that other systems send. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<ApiIntakeSettingsDto> GetSettingsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>All REST API sources. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<ApiSourceDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>One REST API source. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>The newest requests of the source, also the refused ones. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="limit">How many.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<IReadOnlyList<ApiRequestDto>> ListRequestsAsync(BoldIdpCaller caller, Guid sourceId, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>Adds a REST API source. The answer holds the key for the other system. It is shown only this once. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<ApiSourceCreatedDto> CreateAsync(BoldIdpCaller caller, CreateApiSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Replaces the settings of the REST API source. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="request">All settings, also the unchanged ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<ApiSourceDto> UpdateAsync(BoldIdpCaller caller, Guid sourceId, UpdateApiSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Requires signed requests. The answer holds the secret for the signature. It is shown only this once. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<ApiCredentialDto> EnableSigningAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Accepts requests without a signature again. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> DisableSigningAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Makes a new key. It is shown only this once. The old key works until the chosen time is over. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="request">How long the old key still works.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<ApiCredentialDto> RegenerateKeyAsync(BoldIdpCaller caller, Guid sourceId, RegenerateCredentialRequest request, CancellationToken cancellationToken = default);

    /// <summary>Ends the old key now. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> RevokePreviousKeyAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Makes a new secret for the signature. It is shown only this once. The old one works until the chosen time is over. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="request">How long the old secret still works.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<ApiCredentialDto> RegenerateSigningSecretAsync(BoldIdpCaller caller, Guid sourceId, RegenerateCredentialRequest request, CancellationToken cancellationToken = default);

    /// <summary>Ends the old secret now. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> RevokePreviousSigningSecretAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Accepts documents again. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> EnableAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Refuses all documents until <see cref="EnableAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task<ApiSourceDto> DisableAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Deletes the REST API source. Its key stops working. Documents that already came in stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The REST API source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such REST API source.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Takes a document from another system. Your app offers the address <c>/api/v1/inbound/{PublicId}</c> and passes on what it received; Bold IDP checks the key, the allowed addresses and the signature. No caller is needed. A refusal is an answer: send its StatusCode, Code and Detail back, or its RawJson when it was accepted.</summary>
    /// <param name="request">What was received. Body must be the bytes exactly as they came, because the signature covers them.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<InboundResult> ReceiveAsync(InboundUploadRequest request, CancellationToken cancellationToken = default);

    /// <summary>Tells another system how far its document is. Your app offers the address <c>/api/v1/inbound/{PublicId}/documents/{documentId}</c>. No caller is needed.</summary>
    /// <param name="request">What was received.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<InboundResult> GetReceivedStatusAsync(InboundStatusRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Sources of the earlier design: SharePoint, OneDrive and the first form of email sources. For new email, folder, SFTP and REST API sources use the other groups.</summary>
public interface IBoldIdpOtherSources
{
    /// <summary>All sources of the earlier design. Saved secrets are never returned, only their names. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<IntegrationSourceResponse>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The sources of one type. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceType">One of <see cref="ListTypesAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The type is unknown.</exception>
    Task<IReadOnlyList<IntegrationSourceResponse>> ListByTypeAsync(BoldIdpCaller caller, string sourceType, CancellationToken cancellationToken = default);

    /// <summary>One source. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such source.</exception>
    Task<IntegrationSourceResponse> GetAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Adds a source. Its secret must be in an environment variable or a secret store, not in the settings. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The name, type and settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">The name is taken.</exception>
    Task<IntegrationSourceResponse> CreateAsync(BoldIdpCaller caller, CreateIntegrationSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Changes a source. What is not given stays, and a secret left blank keeps its value. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="request">The changes, and the Version from the last answer.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    /// <exception cref="BoldIdpConflictException">Someone else changed it first, or the name is taken.</exception>
    Task<IntegrationSourceResponse> UpdateAsync(BoldIdpCaller caller, Guid sourceId, UpdateIntegrationSourceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes a source. Documents that already came in stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such source.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Tests an email source. The other types have no test and answer <c>NotTested</c>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="request">Other settings to try instead of the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<TestIntegrationSourceResponse> TestAsync(BoldIdpCaller caller, Guid sourceId, TestIntegrationSourceRequest? request = null, CancellationToken cancellationToken = default);

    /// <summary>The types a source can have. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<string>> ListTypesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The ways a source can sign in, for AuthMethod. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<string>> ListSignInMethodsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Tests email settings before they are saved: signs in, opens the folders and counts matching emails. Nothing is imported. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="settings">The settings to test.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<MailboxTestResult> TestMailboxAsync(BoldIdpCaller caller, EmailSourceConfig settings, CancellationToken cancellationToken = default);

    /// <summary>The folders of a mailbox. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="settings">The settings to sign in with.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The settings are wrong, or the mailbox cannot be read.</exception>
    Task<IReadOnlyList<MailboxFolder>> ListMailboxFoldersAsync(BoldIdpCaller caller, EmailSourceConfig settings, CancellationToken cancellationToken = default);

    /// <summary>Turns an email source on. Its settings are checked first. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong or missing.</exception>
    Task<EmailSourceStateResponse> ActivateEmailAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Turns an email source off. Its settings and history stay. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<EmailSourceStateResponse> PauseEmailAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Looks for new emails within a minute. The result appears in <see cref="ListEmailRunsAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task CheckEmailNowAsync(BoldIdpCaller caller, Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>The newest checks of an email source, each with its emails. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="sourceId">The source.</param>
    /// <param name="limit">How many, at most 100.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such email source.</exception>
    Task<IReadOnlyList<EmailIntakeRunDto>> ListEmailRunsAsync(BoldIdpCaller caller, Guid sourceId, int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>Tests the sign-in to a OneDrive or SharePoint library. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="options">Where to sign in.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong, or the sign-in is refused.</exception>
    Task<OneDriveConnectionResult> TestOneDriveAsync(BoldIdpCaller caller, OneDriveConnectionOptions options, CancellationToken cancellationToken = default);

    /// <summary>The files in a folder of OneDrive or SharePoint that match the filter. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="options">Where to sign in, and which files.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong, or the sign-in is refused.</exception>
    Task<IReadOnlyList<OneDriveFileDto>> ListOneDriveFilesAsync(BoldIdpCaller caller, OneDriveFetchOptions options, CancellationToken cancellationToken = default);
}

/// <summary>The end of a sign-in to a mailbox.</summary>
/// <param name="Result">Whether it worked, and for which account.</param>
/// <param name="AppAddress">The address given at the start, to which the window can report back; null when the sign-in is unknown.</param>
public sealed record MailboxSignIn(OAuthSignInResult Result, string? AppAddress);
