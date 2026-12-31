using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BoldIdp.Api.Configuration;

/// <summary>
/// Writes the readiness report as JSON: overall status plus each check's status, description and data. The default endpoint prints only the word
/// "Degraded", which tells an operator nothing about whether the cause is the Syncfusion license, a stopped worker or a review placeholder.
/// </summary>
public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>Writes <paramref name="report"/> to the response as application/json.</summary>
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = report.TotalDuration.TotalMilliseconds,
            entries = report.Entries.ToDictionary(
                entry => entry.Key,
                entry => new
                {
                    status = entry.Value.Status.ToString(),
                    description = entry.Value.Description,
                    data = entry.Value.Data.ToDictionary(item => item.Key, item => item.Value?.ToString())
                })
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, Options));
    }
}
