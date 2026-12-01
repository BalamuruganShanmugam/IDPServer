namespace BoldIdp.Domain.Integrations;

/// <summary>
/// Integration source types (where documents come FROM)
/// </summary>
public enum IntegrationSourceType
{
    WebUpload = 0,
    BatchUpload = 1,
    MobileUpload = 2,
    Email = 3,
    SharePoint = 4,
    OneDrive = 5,
    GoogleDrive = 6,
    AmazonS3 = 7,
    AzureBlob = 8,
    SharedFolder = 9,
    NetworkDrive = 10,
    SFTP = 11,
    REST = 12,
    Salesforce = 13,
    Dropbox = 14,
    Webhook = 15,
    EmailInbox = 16,
}

/// <summary>
/// Integration destination types (where approved documents go TO)
/// </summary>
public enum IntegrationDestinationType
{
    SharePoint = 0,
    SAP = 1,
    AmazonS3 = 2,
    RESTWebhook = 3,
    Salesforce = 4,
    Dynamics = 5,
    SqlDatabase = 6,
    DataLake = 7,
    AnalyticsPlatform = 8,
    LocalInbox = 9,
    SFTP = 10,
}

/// <summary>
/// Configuration status
/// </summary>
public enum IntegrationConfigStatus
{
    Draft = 0,
    Configured = 1,
    Tested = 2,
    Active = 3,
    Disabled = 4,
    Error = 5,
}

/// <summary>
/// Authentication method for the integration
/// </summary>
public enum AuthenticationMethod
{
    None = 0,
    ApiKey = 1,
    OAuth2 = 2,
    BasicAuth = 3,
    BearerToken = 4,
    ServiceAccount = 5,
    ManagedIdentity = 6,
    EnvironmentVariable = 7,
    Kerberos = 8,
    SSHKey = 9,
}

/// <summary>
/// How credentials are stored/referenced
/// </summary>
public enum CredentialReference
{
    Inline = 0,              // ⚠️ Never use in production
    EnvironmentVariable = 1, // Preferred
    SecretStore = 2,         // Key Vault / Secrets Manager
}

/// <summary>
/// Test connection result
/// </summary>
public enum ConnectionTestResult
{
    NotTested = 0,
    Testing = 1,
    Success = 2,
    FailedAuth = 3,
    FailedConnectivity = 4,
    FailedPermission = 5,
    FailedUnknown = 6,
}

/// <summary>
/// Sync frequency for scheduled sources
/// </summary>
public enum SyncFrequency
{
    Manual = 0,
    OncePerHour = 1,
    EveryFourHours = 2,
    OncePerDay = 3,
    EveryThreeDays = 4,
    OncePerWeek = 5,
}

/// <summary>
/// Delivery mode for destinations
/// </summary>
public enum DeliveryMode
{
    Manual = 0,           // User triggers export
    OnApproval = 1,       // Automatic on review approval
    OnSchedule = 2,       // Batch at scheduled times
    OnChangeNotification = 3, // Real-time via webhook
}
