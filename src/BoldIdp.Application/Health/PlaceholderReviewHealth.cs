using BoldIdp.Application.Reviews;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Application.Health;

/// <summary>Readiness reports Degraded while any review dependency is a Phase 1 placeholder.</summary>
public sealed class PlaceholderReviewDependenciesHealthCheck : IHealthCheck
{
    private readonly IEnumerable<IPlaceholderReviewDependency> _placeholders;

    public PlaceholderReviewDependenciesHealthCheck(IEnumerable<IPlaceholderReviewDependency> placeholders) => _placeholders = placeholders;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var active = _placeholders.ToList();
        if (active.Count == 0)
        {
            return Task.FromResult(HealthCheckResult.Healthy("No placeholder review dependencies are active."));
        }

        var data = active.ToDictionary(p => p.Name, p => (object)p.Description);
        return Task.FromResult(HealthCheckResult.Degraded(
            "Review creation is operating with placeholder dependencies: " + string.Join(", ", active.Select(p => p.Name)), data: data));
    }
}

public static class PlaceholderReviewStartup
{
    public static void LogPlaceholderWarnings(IServiceProvider services, ILogger logger)
    {
        foreach (var placeholder in services.GetServices<IPlaceholderReviewDependency>())
        {
            logger.LogWarning("WARNING: {Dependency}. {Description}", placeholder.Name, placeholder.Description);
        }
    }
}
