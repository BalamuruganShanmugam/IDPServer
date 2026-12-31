using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;

namespace BoldIdp.Hosting;

/// <summary>Manage where approved documents are sent to: REST addresses, databases and SFTP servers.</summary>
public interface IBoldIdpDestinations
{
    /// <summary>All destinations. Saved secrets are never returned, only their names. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<IntegrationDestinationResponse>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The destinations of one type. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationType">One of <see cref="ListTypesAsync"/>.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The type is unknown.</exception>
    Task<IReadOnlyList<IntegrationDestinationResponse>> ListByTypeAsync(BoldIdpCaller caller, string destinationType, CancellationToken cancellationToken = default);

    /// <summary>One destination. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    Task<IntegrationDestinationResponse> GetAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default);

    /// <summary>Adds a destination. A REST address must answer, and an SFTP folder is created when it is missing. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The name, type and settings.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">A value is wrong, or the connection fails. For a new SFTP server the errors <c>hostKey</c> and <c>hostKeyStatus</c> hold the key a person must accept first.</exception>
    /// <exception cref="BoldIdpConflictException">The name is taken, or another destination writes to the same table.</exception>
    Task<IntegrationDestinationResponse> CreateAsync(BoldIdpCaller caller, CreateIntegrationDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Changes a destination. What is not given stays, and a secret left blank keeps its value. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="request">The changes, and the Version from the last answer.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    /// <exception cref="BoldIdpValidationException">A value is wrong, or the connection fails.</exception>
    /// <exception cref="BoldIdpConflictException">Someone else changed it first, the name is taken, or another destination writes to the same table.</exception>
    Task<IntegrationDestinationResponse> UpdateAsync(BoldIdpCaller caller, Guid destinationId, UpdateIntegrationDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>How many exports wait for a destination and would stop if it were deleted. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    Task<int> CountWaitingExportsAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a destination. Exports that wait for it stop. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default);

    /// <summary>Tests the connection of a saved destination. A failed test is an answer, not an error. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="request">Other settings to try instead of the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    /// <exception cref="BoldIdpValidationException">A secret must be entered again.</exception>
    Task<TestIntegrationDestinationResponse> TestAsync(BoldIdpCaller caller, Guid destinationId, TestIntegrationDestinationRequest? request = null, CancellationToken cancellationToken = default);

    /// <summary>Tests settings before they are saved. For a new SFTP server the answer holds the key a person must accept. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The type and the settings. With a DestinationId, secrets left blank are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The type is unknown, or a secret must be entered again.</exception>
    Task<TestIntegrationDestinationResponse> TestUnsavedAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Sends one sample document with settings that are not saved yet. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The type and the settings. With a DestinationId, secrets left blank are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The type is unknown, or a secret must be entered again.</exception>
    Task<TestIntegrationDestinationResponse> SendSampleAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Approved documents to try a mapping with: the newest 20 of each schema. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<ApprovedDocument>> ListPreviewDocumentsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>The values of an approved document, as an export sends them. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such approved document.</exception>
    Task<ApprovedDocumentValues> GetPreviewValuesAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The columns of a database table. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The type and the settings. With a DestinationId, secrets left blank are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The table cannot be read.</exception>
    Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>The tables of a database. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The type and the settings. With a DestinationId, secrets left blank are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The database cannot be read.</exception>
    Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>The tables one schema is written to, with their columns. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="request">The type and the settings. With a DestinationId, secrets left blank are the saved ones.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The tables cannot be read.</exception>
    Task<DestinationOperationsService.DatabaseInspection> InspectTablesAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default);

    /// <summary>What a destination with <c>{"mode":"local-inbox"}</c> received. Such a destination is for trying deliveries; nothing leaves Bold IDP. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    /// <exception cref="BoldIdpValidationException">It is not such a destination.</exception>
    Task<IReadOnlyList<LocalInboxDelivery>> ListInboxAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default);

    /// <summary>Delivers documents to a destination with <c>{"mode":"local-inbox"}</c>. For other destinations use <see cref="IBoldIdpExports.ExportDocumentAsync"/>. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="destinationId">The destination.</param>
    /// <param name="documentIds">The documents.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such destination.</exception>
    Task<ManualDeliveryResponse> DeliverAsync(BoldIdpCaller caller, Guid destinationId, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken = default);

    /// <summary>The types a destination can have. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<string>> ListTypesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>When a destination can receive documents. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<string>> ListDeliveryModesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);
}

/// <summary>Manage the secrets that destinations and sources use by name. A setting <c>env:ERP_TOKEN</c> uses the variable ERP_TOKEN.</summary>
public interface IBoldIdpEnvironmentVariables
{
    /// <summary>All variables, without their values. Permission: Integrations.Read.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    Task<IReadOnlyList<EnvironmentVariableDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default);

    /// <summary>Adds a variable, or replaces the value of the one with this name. The value is stored encrypted and never returned. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="name">Upper case letters, digits and underscores, for example <c>ERP_TOKEN</c>.</param>
    /// <param name="value">The secret.</param>
    /// <param name="description">What it is for.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpValidationException">The name or the value is wrong.</exception>
    Task<EnvironmentVariableDto> SaveAsync(BoldIdpCaller caller, string name, string value, string? description = null, CancellationToken cancellationToken = default);

    /// <summary>Changes the value, the description or both. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="variableId">The variable.</param>
    /// <param name="value">The new secret. Leave it out to keep the old one.</param>
    /// <param name="description">The new description. Leave it out to keep the old one.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such variable.</exception>
    Task<EnvironmentVariableDto> UpdateAsync(BoldIdpCaller caller, Guid variableId, string? value = null, string? description = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes a variable. Permission: Integrations.Manage.</summary>
    /// <param name="caller">Who asks.</param>
    /// <param name="variableId">The variable.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    /// <exception cref="BoldIdpNotFoundException">There is no such variable.</exception>
    /// <exception cref="BoldIdpConflictException">A destination, a source or the AI settings still use it; the message names them.</exception>
    Task DeleteAsync(BoldIdpCaller caller, Guid variableId, CancellationToken cancellationToken = default);
}
