namespace BoldIdp.Application.Contracts.Integrations;

/// <summary>
/// Request to create a new integration source configuration
/// </summary>
public sealed record CreateIntegrationSourceRequest
{
    /// <summary>
    /// Display name for the source (e.g., "Main SharePoint Site")
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Type of source
    /// </summary>
    public required string SourceType { get; init; }

    /// <summary>
    /// Authentication method
    /// </summary>
    public required string AuthMethod { get; init; }

    /// <summary>
    /// How to store credentials (EnvironmentVariable recommended)
    /// </summary>
    public required string CredentialRef { get; init; }

    /// <summary>
    /// Environment variable name or vault reference (NEVER inline secrets)
    /// Example: "SHAREPOINT_OAUTH_TOKEN" or "vault://secrets/sharepoint"
    /// </summary>
    public required string CredentialPath { get; init; }

    /// <summary>
    /// Source-specific configuration as JSON
    /// Examples:
    /// SharePoint: { "siteUrl": "https://...", "folderPath": "/documents", "incremental": true }
    /// S3: { "bucket": "my-bucket", "region": "us-east-1", "prefix": "documents/" }
    /// SFTP: { "host": "ftp.example.com", "port": 22, "username": "user" }
    /// Webhook: { "callbackUrl": "https://...", "events": ["document_received"] }
    /// </summary>
    public required string ConfigurationJson { get; init; }

    /// <summary>
    /// Optional description for operators
    /// </summary>
    public string? Notes { get; init; }
}

/// <summary>
/// Response after creating a source
/// </summary>
public sealed record IntegrationSourceResponse
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string SourceType { get; init; }
    public required string Status { get; init; }
    public required string AuthMethod { get; init; }
    public required string CredentialRef { get; init; }
    /// <summary>The configuration with every stored secret blanked; <see cref="SavedSecrets"/> names the ones that are saved.</summary>
    public required string ConfigurationJson { get; init; }

    /// <summary>Settings with a saved secret (for example "secret"). The value is never returned; send it blank to keep it.</summary>
    public IReadOnlyList<string> SavedSecrets { get; init; } = [];
    public required string LastTestResult { get; init; }
    public DateTimeOffset? LastTestedAtUtc { get; init; }
    public DateTimeOffset? LastSyncAtUtc { get; init; }
    public required long TotalDocumentsIngested { get; init; }
    public required bool IsEnabled { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public required int Version { get; init; }
}

/// <summary>
/// Request to update an integration source
/// </summary>
public sealed record UpdateIntegrationSourceRequest
{
    public string? Name { get; init; }
    public string? ConfigurationJson { get; init; }
    public string? CredentialPath { get; init; }
    public string? Notes { get; init; }
    public bool? IsEnabled { get; init; }
    public required int Version { get; init; } // For optimistic concurrency

    /// <summary>The user chose the env:NAME secret again after changing the address or user name. Without it the saved reference is refused there.</summary>
    public bool SecretsEnteredAgain { get; init; }
}

/// <summary>
/// Request to test connection for a source
/// </summary>
public sealed record TestIntegrationSourceRequest
{
    /// <summary>
    /// Use current stored configuration, or override temporarily for testing
    /// </summary>
    public string? OverrideConfigurationJson { get; init; }
    public string? OverrideCredentialPath { get; init; }
}

/// <summary>
/// Result of connection test
/// </summary>
public sealed record TestIntegrationSourceResponse
{
    public required string Result { get; init; } // Success, FailedAuth, FailedConnectivity, etc.
    public string? Message { get; init; }
    public string? ErrorDetails { get; init; }
    public DateTimeOffset TestedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
