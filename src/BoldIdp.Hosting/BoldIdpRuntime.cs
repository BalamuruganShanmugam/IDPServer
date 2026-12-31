using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using BoldIdp.Application;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Health;
using BoldIdp.Application.Identity;
using BoldIdp.Application.Processing;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.SharedKernel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Hosting;

/// <summary>Runs the shared core inside the app, with its own services, and checks every call before it reaches the core.</summary>
internal sealed class BoldIdpRuntime : IHostedService, IAsyncDisposable
{
    public const string NoDownload = "The caller's roles do not allow downloading files.";

    private readonly BoldIdpOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly List<IHostedService> _running = [];
    private readonly PartitionedRateLimiter<string> _signInLimit = PartitionedRateLimiter.Create<string, string>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = AuthService.AttemptsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    private ServiceProvider? _services;
    private volatile bool _started;

    public BoldIdpRuntime(BoldIdpOptions options, IHostEnvironment environment, ILoggerFactory loggers)
    {
        _options = options;
        _environment = environment;
        _loggers = loggers;
        _logger = loggers.CreateLogger("BoldIdp.Hosting");
    }

    /// <summary>The core's services. The app never sees them.</summary>
    internal IServiceProvider Services => _services ?? throw new InvalidOperationException("Bold IDP has not started yet.");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        CheckSettings();
        _services = BuildServices();

        // As in the server's start-up: wrong settings stop the app now, not at the first document.
        _services.GetService<IStartupValidator>()?.Validate();
        _services.GetRequiredService<ISecretProtector>();
        SyncfusionLicenseBootstrapper.Register(_services.GetRequiredService<IConfiguration>()["Syncfusion:LicenseKey"], _loggers.CreateLogger("BoldIdp.Syncfusion"));

        try
        {
            foreach (var worker in _services.GetServices<IHostedService>())
            {
                _running.Add(worker);
                await worker.StartAsync(cancellationToken);
                if (worker is BackgroundService { ExecuteTask: { } work }) WatchForFailure(worker, work);
            }
        }
        catch
        {
            await StopAsync(CancellationToken.None);
            throw;
        }

        _started = true;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _started = false;
        for (var i = _running.Count - 1; i >= 0; i--)
        {
            try
            {
                await _running[i].StopAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                // The others must still stop: the last one writes unsaved changes to the database.
                _logger.LogError(ex, "Bold IDP background work {Worker} did not stop cleanly.", _running[i].GetType().Name);
            }
        }

        _running.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _signInLimit.DisposeAsync();
        if (_services is not null) await _services.DisposeAsync();
    }

    /// <summary>Checks the login way, the caller and the permission, then runs the method and translates its errors.</summary>
    public async Task<T> RunAsync<T>(string group, string method, BoldIdpCaller? caller, Func<Call, Task<T>> action, CancellationToken cancellationToken)
    {
        var operation = Operations.Get(group, method);
        if (!_started) throw new InvalidOperationException("Bold IDP has not started yet, or it has stopped.");
        if (group is nameof(IBoldIdpClient.Auth) or nameof(IBoldIdpClient.Users) && _options.SignIn != BoldIdpSignIn.BoldIdp)
        {
            throw new BoldIdpNotAvailableException("Your app signs users in (BoldIdpOptions.SignIn is App), so Bold IDP has no users.");
        }

        await using var scope = Services.CreateAsyncScope();
        try
        {
            var principal = operation.NeedsCaller ? await ResolveAsync(caller, scope.ServiceProvider, cancellationToken) : new ClaimsPrincipal();
            if (!operation.IsAllowed(principal))
            {
                throw new BoldIdpForbiddenException($"The caller's roles do not include {operation.Permission}.");
            }

            if (!operation.IsDownloadAllowed(principal))
            {
                throw new BoldIdpForbiddenException(NoDownload);
            }

            CorrelationContext.Current = Guid.NewGuid().ToString("N");
            using (CallerContext.Use(principal))
            {
                return await action(new Call(scope.ServiceProvider, principal, cancellationToken));
            }
        }
        catch (Exception ex) when (ErrorTranslation.Translate(ex) is not null)
        {
            throw ErrorTranslation.Translate(ex)!;
        }
    }

    /// <summary>Counts one sign-in attempt of this address, and refuses it when there were too many.</summary>
    public void CountSignInAttempt(string clientIpAddress)
    {
        if (!IPAddress.TryParse(clientIpAddress, out var address))
        {
            throw new ArgumentException("Give the IP address of the user's computer. Without it, password guessing could not be slowed down.", nameof(clientIpAddress));
        }

        // The same computer can appear as 10.0.0.1 and as ::ffff:10.0.0.1.
        var key = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        using var lease = _signInLimit.AttemptAcquire(key);
        if (!lease.IsAcquired) throw new BoldIdpTooManyAttemptsException();
    }

    private async Task<ClaimsPrincipal> ResolveAsync(BoldIdpCaller? caller, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (caller is null) throw new BoldIdpSignInRequiredException("A caller is needed.");
        if (caller.SignIn != _options.SignIn)
        {
            throw new BoldIdpSignInRequiredException(_options.SignIn == BoldIdpSignIn.App
                ? "Your app signs users in, so create the caller with BoldIdpCaller.FromApp."
                : "Bold IDP signs users in, so create the caller with BoldIdpCaller.FromSession.");
        }

        if (caller.AccessToken is not { } token)
        {
            return CallerPrincipal.ForApp(caller.UserId, caller.Name, caller.Roles, "BoldIdpHosting");
        }

        var (user, session) = await services.GetRequiredService<AuthService>().AuthenticateAsync(token, cancellationToken)
            ?? throw new BoldIdpSignInRequiredException("The session is invalid or has expired.");
        return CallerPrincipal.ForSession(user, session, "BoldIdpHosting");
    }

    private void CheckSettings()
    {
        if (_options.SignIn is not { } signIn || !Enum.IsDefined(signIn)) throw Wrong(nameof(BoldIdpOptions.SignIn), "choose App or BoldIdp");

        // Read as the core will read them, so that the same setting given through Settings counts too.
        var configuration = _options.ToConfiguration(_environment.IsDevelopment());
        var provider = configuration["Database:Provider"];
        if (string.IsNullOrWhiteSpace(provider)) throw Wrong(nameof(BoldIdpOptions.DatabaseProvider), "use PostgreSql or SqlServer");
        DatabaseProvider database;
        try
        {
            database = DatabaseProviderResolver.Resolve(new DatabaseOptions { Provider = provider });
        }
        catch (InvalidOperationException)
        {
            throw Wrong(nameof(BoldIdpOptions.DatabaseProvider), $"'{provider}' is not supported, use PostgreSql or SqlServer");
        }

        if (database == DatabaseProvider.InMemory && !_environment.IsDevelopment())
        {
            throw Wrong(nameof(BoldIdpOptions.DatabaseProvider), "InMemory loses all data at a restart and is allowed only in the Development environment");
        }

        if (database != DatabaseProvider.InMemory && string.IsNullOrWhiteSpace(configuration["Database:ConnectionString"]))
        {
            throw Wrong(nameof(BoldIdpOptions.ConnectionString), $"it is needed for {database}");
        }

        if (string.IsNullOrWhiteSpace(configuration["Integrations:SecretEncryptionKey"]))
        {
            throw Wrong(nameof(BoldIdpOptions.SecretEncryptionKey), "set it to 32 random bytes as base64, and keep it safe");
        }

        static InvalidOperationException Wrong(string option, string what) =>
            new($"Bold IDP cannot start: {nameof(BoldIdpOptions)}.{option} is missing or wrong; {what}.");
    }

    private ServiceProvider BuildServices()
    {
        var configuration = _options.ToConfiguration(_environment.IsDevelopment());
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddSingleton(_environment);
        services.AddLogging();
        services.AddSingleton(_loggers);

        // The same two calls as in the server.
        services.AddApplication();
        services.AddInfrastructure(configuration);

        // Together with the checks of the database and the storage, the ones the server has.
        services.AddHealthChecks()
            .AddCheck<PlaceholderReviewDependenciesHealthCheck>("review-placeholders")
            .AddCheck<SyncfusionConfigurationHealthCheck>("syncfusion")
            .AddCheck<ProcessingWorkerHealthCheck>("processing-worker");

        services.AddSingleton<CallerContext>();
        services.AddSingleton<ICallerPrincipalAccessor>(sp => sp.GetRequiredService<CallerContext>());
        services.AddSingleton<IAuditRequestContext>(sp => sp.GetRequiredService<CallerContext>());
        if (_options.SignIn == BoldIdpSignIn.App) services.AddSingleton<IReviewerRoleLookup, AppReviewers>();
        if (!_environment.IsDevelopment())
        {
            // As in the server: a random key for the review history is for development only.
            services.PostConfigure<AuditIntegrityOptions>(o => o.AllowEphemeralKey = false);
        }

        _options.ReplaceServices?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private void WatchForFailure(IHostedService worker, Task work) => _ = work.ContinueWith(
        t => _logger.LogCritical(t.Exception, "Bold IDP background work {Worker} has stopped after an error. Restart the app.", worker.GetType().Name),
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}

/// <summary>When the app signs users in, Bold IDP does not know them. The app checks who may get a review.</summary>
internal sealed class AppReviewers : IReviewerRoleLookup
{
    public Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
}

/// <summary>One checked call: the core's services and the resolved caller.</summary>
internal sealed record Call(IServiceProvider Services, ClaimsPrincipal Principal, CancellationToken CancellationToken);
