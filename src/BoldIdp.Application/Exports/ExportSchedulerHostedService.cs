using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Exports;

/// <summary>Background Processing Service of S-009A §31: runs one scheduler pass every poll interval (default 30 seconds).</summary>
public sealed class ExportSchedulerHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ExportSchedulerOptions _options;
    private readonly ILogger<ExportSchedulerHostedService> _logger;

    public ExportSchedulerHostedService(IServiceScopeFactory scopes, IOptions<ExportSchedulerOptions> options, ILogger<ExportSchedulerHostedService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled) return;
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ExportScheduler>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Export scheduler pass failed; it will run again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
