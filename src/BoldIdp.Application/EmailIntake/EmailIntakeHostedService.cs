using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Background worker that runs every active Email source on its schedule, and immediately when "Check now" is requested.
/// </summary>
public sealed class EmailIntakeHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IEmailIntakeRunStore _runs;
    private readonly IOptions<EmailIntakeOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<EmailIntakeHostedService> _logger;

    public EmailIntakeHostedService(
        IServiceScopeFactory scopes,
        IEmailIntakeRunStore runs,
        IOptions<EmailIntakeOptions> options,
        TimeProvider time,
        ILogger<EmailIntakeHostedService> logger)
    {
        _scopes = scopes;
        _runs = runs;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tick = TimeSpan.FromSeconds(Math.Clamp(_options.Value.TickSeconds, 5, 3600));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunDueSourcesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email intake pass failed.");
            }

            try
            {
                await _runs.WaitForRequestAsync(tick, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // For example a database outage that outlasts EF Core's own retries. An exception that leaves this method stops the whole server.
                _logger.LogError(ex, "Waiting for an email import request failed; retrying.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Runs every source that is due or was requested. Public for tests.</summary>
    public async Task RunDueSourcesAsync(CancellationToken cancellationToken)
    {
        var requested = _runs.TakeRequestedRuns().ToHashSet();

        using var scope = _scopes.CreateScope();
        var sources = scope.ServiceProvider.GetRequiredService<IIntegrationSourceRepository>();
        var intake = scope.ServiceProvider.GetRequiredService<IEmailIntakeService>();

        var emailSources = await sources.GetByTypeAsync(EmailIntakeConstants.IntegrationTenantId, IntegrationSourceType.Email, cancellationToken);
        var now = _time.GetUtcNow();

        foreach (var source in emailSources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var manual = requested.Contains(source.Id);
            if (!manual && !IsDue(source, now))
            {
                continue;
            }

            await intake.RunAsync(source, manual ? "Manual" : "Scheduled", cancellationToken);
        }
    }

    /// <summary>A source is due when it is turned on and its check interval has passed since the last run.</summary>
    public static bool IsDue(IntegrationSource source, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!source.IsEnabled || source.Status is not (IntegrationConfigStatus.Active or IntegrationConfigStatus.Error))
        {
            return false;
        }

        var config = EmailSourceConfig.TryParse(source.ConfigurationJson);
        if (config is null)
        {
            return false;
        }

        var interval = TimeSpan.FromMinutes(Math.Clamp(config.PollMinutes, EmailSourceConfig.MinPollMinutes, EmailSourceConfig.MaxPollMinutes));
        return source.LastSyncAtUtc is null || nowUtc - source.LastSyncAtUtc.Value >= interval;
    }
}
