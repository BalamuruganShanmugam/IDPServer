using BoldIdp.Contracts.Common;
using BoldIdp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace BoldIdp.Api.Middlewares;

internal sealed class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers.TryGetValue(AppConstants.CorrelationIdHeader, out var headerValue)
            ? headerValue.ToString()
            : Guid.NewGuid().ToString("N");

        CorrelationContext.Current = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[AppConstants.CorrelationIdHeader] = correlationId;
            return Task.CompletedTask;
        });

        await _next(context);
    }
}

internal sealed class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("HTTP {Method} {Path} started", context.Request.Method, context.Request.Path);

        await _next(context);

        stopwatch.Stop();
        _logger.LogInformation("HTTP {Method} {Path} completed with {StatusCode} in {ElapsedMs}ms", context.Request.Method, context.Request.Path, context.Response.StatusCode, stopwatch.ElapsedMilliseconds);
    }
}

internal sealed class ResponseStandardizationMiddleware
{
    private readonly RequestDelegate _next;

    public ResponseStandardizationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[AppConstants.ResponseStandardizationHeader] = "true";
            if (!context.Response.Headers.ContainsKey(AppConstants.CorrelationIdHeader) && !string.IsNullOrWhiteSpace(CorrelationContext.Current))
            {
                context.Response.Headers[AppConstants.CorrelationIdHeader] = CorrelationContext.Current;
            }

            return Task.CompletedTask;
        });

        await _next(context);
    }
}

internal sealed class ValidationMiddleware
{
    private readonly RequestDelegate _next;

    public ValidationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        await _next(context);
    }
}

internal sealed class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    private readonly bool _showDetails;

    public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger, Microsoft.Extensions.Hosting.IHostEnvironment? environment = null)
    {
        _next = next;
        _logger = logger;
        // The exception text can hold internal details (SQL, paths, host names); callers outside development get a reference instead.
        _showDetails = environment is null || environment.EnvironmentName is "Development" or "Testing";
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (BoldIdp.Domain.DocumentLifecycleException ex)
        {
            _logger.LogWarning(ex, "Lifecycle transition rejected for request {Path}", context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(ApiResponse<string>.Failure("Lifecycle transition rejected.", ex.Message)));
            }
        }
        catch (FluentValidation.ValidationException ex)
        {
            // The caller sent something the request validator refuses: say what, instead of answering with a server error.
            if (!context.Response.HasStarted)
            {
                var messages = ex.Errors.Select(e => e.ErrorMessage).DefaultIfEmpty(ex.Message).Distinct(StringComparer.Ordinal).ToArray();
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(ApiResponse<string>.Failure(string.Join(" ", messages), messages), JsonSerializerOptions.Web));
            }
        }
        catch (BoldIdp.Application.Identity.OutOfScopeException)
        {
            // D-06: an object outside the caller's schema scope looks like one that does not exist.
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(ApiResponse<string>.Failure("Not found.", "Not found.")));
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser closed or gave up on the request (page change, reload, client timeout); it is not a server fault.
            _logger.LogInformation("Request {Path} was cancelled by the client", context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception processing request {Path} (reference {TraceId})", context.Request.Path, context.TraceIdentifier);

            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/json";

                var payload = ApiResponse<string>.Failure("An unexpected error occurred.", _showDetails ? ex.Message : $"Reference: {context.TraceIdentifier}");
                await context.Response.WriteAsync(JsonSerializer.Serialize(payload));
            }
        }
    }
}