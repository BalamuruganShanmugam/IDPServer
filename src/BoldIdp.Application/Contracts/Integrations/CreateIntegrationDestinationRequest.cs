namespace BoldIdp.Application.Contracts.Integrations;

/// <summary>
/// Request to create a new integration destination configuration
/// </summary>
public sealed record CreateIntegrationDestinationRequest
{
    /// <summary>
    /// Display name for the destination (e.g., "SAP Purchase Orders")
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Type of destination
    /// </summary>
    public required string DestinationType { get; init; }

    /// <summary>
    /// Authentication method
    /// </summary>
    public required string AuthMethod { get; init; }

    /// <summary>
    /// How to store credentials
    /// </summary>
    public required string CredentialRef { get; init; }

    /// <summary>
    /// Environment variable name or vault reference
    /// </summary>
    public required string CredentialPath { get; init; }

    /// <summary>
    /// Destination-specific configuration as JSON
    /// Examples:
    /// SharePoint: { "siteUrl": "https://...", "folderPath": "/archive", "overwrite": false }
    /// SAP: { "system": "ERP", "rfcDestination": "SAP_ERP", "tableName": "DOCUMENTS", "fieldMapping": {...} }
    /// S3: { "bucket": "archive-bucket", "region": "us-west-2", "prefix": "documents/" }
    /// REST Webhook: { "endpoint": "https://api.example.com/documents", "method": "POST", "headers": {...} }
    /// Salesforce: { "instance": "production", "objectType": "Document__c", "fieldMapping": {...} }
    /// </summary>
    public required string ConfigurationJson { get; init; }

    /// <summary>
    /// When to deliver documents to this destination
    /// </summary>
    public required string DeliveryMode { get; init; }

    /// <summary>
    /// Optional description
    /// </summary>
    public string? Notes { get; init; }

    /// <summary>Database only: structure changes the user confirmed in the wizard, applied before the destination is saved.</summary>
    public IReadOnlyList<BoldIdp.Application.Abstractions.DatabaseSchemaChange>? DatabaseChanges { get; init; }
}

/// <summary>
/// Response after creating a destination
/// </summary>
public sealed record IntegrationDestinationResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string DestinationType { get; init; }
    public required string Status { get; init; }
    public required string AuthMethod { get; init; }
    public required string CredentialRef { get; init; }
    /// <summary>The configuration with every stored secret blanked; <see cref="SavedSecrets"/> names the ones that are saved.</summary>
    public required string ConfigurationJson { get; init; }

    /// <summary>Settings with a saved secret (for example "secret"). The value is never returned; send it blank to keep it.</summary>
    public IReadOnlyList<string> SavedSecrets { get; init; } = [];
    public required string DeliveryMode { get; init; }
    public required string LastTestResult { get; init; }
    public DateTimeOffset? LastTestedAtUtc { get; init; }
    public DateTimeOffset? LastDeliveryAtUtc { get; init; }
    public required long TotalDocumentsDelivered { get; init; }
    public required long TotalDeliveryFailures { get; init; }
    public required bool IsEnabled { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public required int Version { get; init; }
}

/// <summary>
/// Request to update an integration destination
/// </summary>
public sealed record UpdateIntegrationDestinationRequest
{
    public string? Name { get; init; }
    public string? ConfigurationJson { get; init; }
    public string? CredentialPath { get; init; }
    public string? DeliveryMode { get; init; }
    public string? Notes { get; init; }
    public bool? IsEnabled { get; init; }
    public required int Version { get; init; }

    /// <summary>The user chose the env:NAME secret again after changing the address or user name. Without it the saved reference is refused there.</summary>
    public bool SecretsEnteredAgain { get; init; }

    /// <summary>Database only: structure changes the user confirmed in the wizard, applied before the destination is saved.</summary>
    public IReadOnlyList<BoldIdp.Application.Abstractions.DatabaseSchemaChange>? DatabaseChanges { get; init; }
}

/// <summary>
/// Request to test connection for a destination
/// </summary>
public sealed record TestIntegrationDestinationRequest
{
    public string? OverrideConfigurationJson { get; init; }
    public string? OverrideCredentialPath { get; init; }
}

/// <summary>
/// Result of destination connection test
/// </summary>
public sealed record TestIntegrationDestinationResponse
{
    public required string Result { get; init; }
    public string? Message { get; init; }
    public string? ErrorDetails { get; init; }

    /// <summary>SFTP: the host key the server showed ("SHA256:...").</summary>
    public string? HostKey { get; init; }

    /// <summary>SFTP: "Unknown" when a person must accept the key first, "Changed" when it is not the saved one; otherwise null.</summary>
    public string? HostKeyStatus { get; init; }
    public DateTimeOffset TestedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Request to manually trigger delivery of documents
/// </summary>
public sealed record ManualDeliveryRequest
{
    /// <summary>
    /// Document IDs to deliver
    /// </summary>
    public required IEnumerable<Guid> DocumentIds { get; init; }

    /// <summary>
    /// Optional review that triggered this (for audit trail)
    /// </summary>
    public Guid? ReviewId { get; init; }
}

/// <summary>
/// Response from manual delivery trigger
/// </summary>
public sealed record ManualDeliveryResponse
{
    public required Guid DeliveryJobId { get; init; }
    public required string Status { get; init; }
    public required int DocumentCount { get; init; }
    public string? Message { get; init; }
}

/// <summary>Unsaved destination configuration used for test, sample and column discovery.</summary>
public sealed record AdHocDestinationRequest
{
    public required string DestinationType { get; init; }
    public required string ConfigurationJson { get; init; }

    /// <summary>The saved destination being edited; its saved secrets are used where the configuration leaves them blank.</summary>
    public Guid? DestinationId { get; init; }

    /// <summary>The user chose the env:NAME secret again after changing the address or user name. Without it the saved reference is refused there.</summary>
    public bool SecretsEnteredAgain { get; init; }

    /// <summary>REST and SFTP sample only: the schema-shaped payload the wizard previews, before field mapping. Fixed sample data when empty.</summary>
    public string? SamplePayloadJson { get; init; }

    /// <summary>The document schema whose mapping is used (REST and SFTP sample, database sample and table inspection).</summary>
    public string? SchemaName { get; init; }
}
