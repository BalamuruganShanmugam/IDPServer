using Microsoft.Extensions.Configuration;

namespace BoldIdp.Hosting;

/// <summary>Who signs the users in.</summary>
public enum BoldIdpSignIn
{
    /// <summary>Your app signs users in and tells Bold IDP who calls and with which roles. See <see cref="BoldIdpCaller.FromApp"/>.</summary>
    App = 1,

    /// <summary>Bold IDP keeps the users and passwords and signs them in. See <see cref="IBoldIdpAuth"/> and <see cref="BoldIdpCaller.FromSession"/>.</summary>
    BoldIdp = 2
}

/// <summary>Settings of Bold IDP inside your app.</summary>
public sealed class BoldIdpOptions
{
    /// <summary>Who signs the users in. Required; there is no default.</summary>
    public BoldIdpSignIn? SignIn { get; set; }

    /// <summary><c>PostgreSql</c> or <c>SqlServer</c>. Required. <c>InMemory</c> is accepted only in the Development environment; it keeps nothing after a restart.</summary>
    public string? DatabaseProvider { get; set; }

    /// <summary>The connection to Bold IDP's own database. Required for <c>PostgreSql</c> and <c>SqlServer</c>. Do not share it with a running Bold IDP server.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Where uploaded files are kept: <c>Local</c>, <c>S3</c>, <c>AzureBlob</c> or <c>GoogleCloudStorage</c>. The default is <c>Local</c>.</summary>
    public string? StorageProvider { get; set; }

    /// <summary>The folder for uploaded files when <see cref="StorageProvider"/> is <c>Local</c>.</summary>
    public string? StorageRootPath { get; set; }

    /// <summary>
    /// The key that encrypts stored passwords and signs the review history: 32 random bytes as base64. Required.
    /// Keep it safe and do not change it: without it, stored secrets cannot be read again.
    /// </summary>
    public string? SecretEncryptionKey { get; set; }

    /// <summary>
    /// Any other Bold IDP server setting by its usual name, for example <c>Settings["Syncfusion:LicenseKey"]</c>.
    /// The properties above win over the same setting given here.
    /// </summary>
    public IDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>For this repository's own tests: puts a stand-in in the place of an outside service, for example an SFTP server.</summary>
    internal Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? ReplaceServices { get; set; }

    internal IConfiguration ToConfiguration(bool isDevelopment)
    {
        var values = new Dictionary<string, string?>(Settings, StringComparer.OrdinalIgnoreCase);
        Set("Database:Provider", DatabaseProvider);
        Set("Database:ConnectionString", ConnectionString);
        Set("Storage:Provider", StorageProvider);
        Set("Storage:RootPath", StorageRootPath);
        Set("Integrations:SecretEncryptionKey", SecretEncryptionKey);
        if (!isDevelopment)
        {
            // Simulated mailboxes are for development only, as in the server.
            values["EmailIntake:ConnectorMode"] = Application.EmailIntake.EmailIntakeOptions.LiveMode;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        void Set(string key, string? value)
        {
            if (value is not null) values[key] = value;
        }
    }
}
