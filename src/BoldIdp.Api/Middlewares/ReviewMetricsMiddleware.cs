using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;

namespace BoldIdp.Api.Middlewares;

/// <summary>Request count, 5xx error count and duration for /api/v1/reviews (S-004R §13, T-11.4.1). Export is left to the host's metrics pipeline.</summary>
internal sealed class ReviewMetricsMiddleware
{
    public const string MeterName = "BoldIdp.Reviews";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Requests = Meter.CreateCounter<long>("review.api.requests");
    private static readonly Counter<long> Errors = Meter.CreateCounter<long>("review.api.errors");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("review.api.duration", "ms");

    private readonly RequestDelegate _next;

    public ReviewMetricsMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1/reviews", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();
            var tags = new KeyValuePair<string, object?>("method", context.Request.Method);
            Requests.Add(1, tags);
            Duration.Record(sw.Elapsed.TotalMilliseconds, tags);
            if (context.Response.StatusCode >= 500)
            {
                Errors.Add(1, tags);
            }
        }
    }
}
