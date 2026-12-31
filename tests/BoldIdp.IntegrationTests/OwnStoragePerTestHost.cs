using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;

[assembly: HostingStartup(typeof(BoldIdp.IntegrationTests.OwnStoragePerTestHost))]

namespace BoldIdp.IntegrationTests;

/// <summary>
/// Gives every test host its own folder for the key ring. By default it is in the local application data of the person who
/// runs the tests: test hosts then disturbed each other ("Access to the path is denied") and wrote into the data of a local installation.
/// </summary>
public sealed class OwnStoragePerTestHost : IHostingStartup
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), $"boldidp-integration-tests-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void Register()
    {
        IgnoreSettingsOfTheLocalInstallation();
        Environment.SetEnvironmentVariable("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", typeof(OwnStoragePerTestHost).Assembly.GetName().Name);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* a host still holds a file: it is only a temporary folder */ }
            catch (UnauthorizedAccessException) { }
        };
    }

    /// <summary>
    /// A Command Prompt that was used to start the server still has its database and licence settings. Without this, the tests run against
    /// that database: they fill it with test data and fail. Only this test process is changed.
    /// </summary>
    private static void IgnoreSettingsOfTheLocalInstallation()
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList())
        {
            var setting = name.Replace("__", ":", StringComparison.Ordinal);
            if (setting.StartsWith("Database:", StringComparison.OrdinalIgnoreCase) || setting.StartsWith("Syncfusion:", StringComparison.OrdinalIgnoreCase))
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    public void Configure(IWebHostBuilder builder) =>
        builder.UseSetting("ApiIntake:DataProtectionKeysPath", Path.Combine(Root, Guid.NewGuid().ToString("N")));
}
