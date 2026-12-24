using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;

[assembly: HostingStartup(typeof(BoldIdp.IntegrationTests.OwnStoragePerTestHost))]

namespace BoldIdp.IntegrationTests;

/// <summary>
/// Gives every test host its own folder for source files, ledgers and keys. By default they are in the local application data of the person who
/// runs the tests: test hosts then disturbed each other ("Access to the path is denied") and wrote into the data of a local installation.
/// </summary>
public sealed class OwnStoragePerTestHost : IHostingStartup
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), $"boldidp-integration-tests-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void Register()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", typeof(OwnStoragePerTestHost).Assembly.GetName().Name);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* a host still holds a file: it is only a temporary folder */ }
            catch (UnauthorizedAccessException) { }
        };
    }

    public void Configure(IWebHostBuilder builder) =>
        builder.UseSetting("EmailIntake:Storage:Path", Path.Combine(Root, Guid.NewGuid().ToString("N")));
}
