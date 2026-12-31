using System.Security.Cryptography;
using BoldIdp.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BoldIdp.HostingTests;

/// <summary>A small app that uses the library, as another team's app would. Nothing survives the test.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    public const string AdminEmail = "admin@example.test";

    /// <summary>Made up for each test run.</summary>
    public static readonly string AdminPassword = "T3st!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    private readonly string _folder;
    private readonly string? _database;

    private TestApp(IHost host, string folder, string? database)
    {
        Host = host;
        _folder = folder;
        _database = database;
    }

    public IHost Host { get; }

    public IBoldIdpClient Idp => Host.Services.GetRequiredService<IBoldIdpClient>();

    /// <summary>Bold IDP's own services, for arranging and checking what the trial has no public method for yet.</summary>
    public IServiceProvider Inner => Host.Services.GetRequiredService<BoldIdpRuntime>().Services;

    public static async Task<TestApp> StartAsync(BoldIdpSignIn? signIn = BoldIdpSignIn.App, Action<BoldIdpOptions>? change = null, string environment = "Development")
    {
        var folder = Path.Combine(Path.GetTempPath(), $"boldidp-hosting-tests-{Guid.NewGuid():N}");
        string? database = null;
        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, DisableDefaults = true });
        builder.Services.AddBoldIdp(o =>
        {
            o.SignIn = signIn;
            o.DatabaseProvider = "InMemory";
            o.StorageProvider = "Local";
            o.StorageRootPath = Path.Combine(folder, "files");
            o.SecretEncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            o.Settings["ApiIntake:DataProtectionKeysPath"] = Path.Combine(folder, "keys");
            if (signIn == BoldIdpSignIn.BoldIdp)
            {
                o.Settings["Identity:BootstrapAdmin:Name"] = "Admin";
                o.Settings["Identity:BootstrapAdmin:Email"] = AdminEmail;
                o.Settings["Identity:BootstrapAdmin:Password"] = AdminPassword;
            }

            change?.Invoke(o);
            // Tests of a wrong setting keep it; all others run on the real database when one is given.
            if (o.DatabaseProvider == "InMemory" && environment == "Development") database = TestDatabase.Use(o);
        });
        var app = new TestApp(builder.Build(), folder, database);
        try
        {
            await app.Host.StartAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public static BoldIdpCaller Caller(BoldIdpRole role, string name = "Priya", Guid? id = null) =>
        BoldIdpCaller.FromApp(id ?? Guid.NewGuid(), name, [role]);

    public async ValueTask DisposeAsync()
    {
        await Host.StopAsync();
        if (Host is IAsyncDisposable disposable) await disposable.DisposeAsync();
        else Host.Dispose();
        if (_database is not null) await TestDatabase.DropAsync(_database);
        DeleteFolder(_folder);
    }

    internal static void DeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { /* only a temporary folder */ }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>The Docker server's program, in this process, to compare the library with.</summary>
public sealed class ServerFixture : WebApplicationFactory<Program>
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"boldidp-hosting-tests-server-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ApiIntake:DataProtectionKeysPath", Path.Combine(_folder, "keys"));
        builder.UseSetting("Storage:RootPath", Path.Combine(_folder, "files"));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) TestApp.DeleteFolder(_folder);
    }
}
