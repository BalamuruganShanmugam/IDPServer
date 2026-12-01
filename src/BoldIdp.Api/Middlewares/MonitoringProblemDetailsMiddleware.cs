using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Api.Middlewares;

/// <summary>Empty 401 and 403 answers on the Monitor and Analytics routes get an application/problem+json body (ST-011, R11.3).</summary>
public sealed class MonitoringProblemDetailsMiddleware
{
    public static readonly PathString[] Prefixes = ["/api/v1/monitor", "/api/v1/analytics"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;

    public MonitoringProblemDetailsMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        await _next(context);

        var status = context.Response.StatusCode;
        if (status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
            || context.Response.HasStarted
            || !string.IsNullOrEmpty(context.Response.ContentType)
            || !Prefixes.Any(p => context.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var problem = new ProblemDetails
        {
            Status = status,
            Title = status == StatusCodes.Status401Unauthorized ? "Authentication is required." : "Forbidden",
            Detail = status == StatusCodes.Status401Unauthorized
                ? "Sign in to view monitoring and analytics."
                : "The caller lacks the Analytics.Read permission required for monitoring and analytics.",
            Instance = context.Request.Path
        };
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(problem, Json));
    }
}
