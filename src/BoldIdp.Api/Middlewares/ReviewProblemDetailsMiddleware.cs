using System.Text.Json;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Domain.Reviews;
using BoldIdp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Api.Middlewares;

/// <summary>
/// Review API failures as RFC 9457 application/problem+json (S-004R 2.11). Applies only to /api/v1/reviews,
/// including 401/403 produced by authorization and 404 for unknown review routes, and to refusals of the older approve address
/// (/api/v1/documents/{id}/review/approve), which approves through the same command.
/// The other older write addresses (fields, save, reject) only report a review refusal this way, such as a lock held by another user.
/// </summary>
public sealed class ReviewProblemDetailsMiddleware
{
    public const string PathPrefix = "/api/v1/reviews";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<ReviewProblemDetailsMiddleware> _logger;

    public ReviewProblemDetailsMiddleware(RequestDelegate next, ILogger<ReviewProblemDetailsMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsOlderWrite(context.Request.Path))
        {
            await InvokeOlderWriteAsync(context);
            return;
        }

        var olderApprove = IsOlderApprove(context.Request.Path);
        if (!olderApprove && !context.Request.Path.StartsWithSegments(PathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        try
        {
            await _next(context);
        }
        catch (Exception ex) when (!context.Response.HasStarted && !(ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
        {
            var problem = ReviewProblemMapper.Map(ex, context.Request.Path, CorrelationContext.Current);
            if (problem.Status == StatusCodes.Status500InternalServerError)
            {
                // Not a review refusal (an archived document, for example): the documents API answers it as for its other addresses.
                if (olderApprove) throw;
                _logger.LogError(ex, "Unhandled exception processing review request {Path}", context.Request.Path);
            }

            context.Response.Clear();
            await WriteAsync(context, problem);
            return;
        }

        if (olderApprove) return;

        var status = context.Response.StatusCode;
        if (!context.Response.HasStarted && context.Response.ContentLength is null or 0 && string.IsNullOrEmpty(context.Response.ContentType)
            && status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
        {
            Exception cause = status switch
            {
                StatusCodes.Status401Unauthorized => new ReviewUnauthorizedException("Authentication is required."),
                StatusCodes.Status403Forbidden => new ReviewForbiddenException("The caller lacks the permission required for this operation."),
                _ => new ReviewNotFoundException(Guid.Empty)
            };
            var problem = ReviewProblemMapper.Map(cause, context.Request.Path, CorrelationContext.Current);
            if (status == StatusCodes.Status404NotFound)
            {
                problem.Detail = "The requested review resource was not found.";
            }

            await WriteAsync(context, problem);
        }
    }

    /// <summary>Everything except a review refusal is answered as for the other document addresses.</summary>
    private async Task InvokeOlderWriteAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ReviewDomainException ex) when (!context.Response.HasStarted)
        {
            context.Response.Clear();
            await WriteAsync(context, ReviewProblemMapper.Map(ex, context.Request.Path, CorrelationContext.Current));
        }
    }

    private static bool IsOlderApprove(PathString path) => IsOlder(path, "/review/approve");

    private static bool IsOlderWrite(PathString path) => IsOlder(path, "/review/fields") || IsOlder(path, "/review/save") || IsOlder(path, "/review/reject");

    private static bool IsOlder(PathString path, string address) =>
        path.StartsWithSegments("/api/v1/documents", StringComparison.OrdinalIgnoreCase) && path.Value!.TrimEnd('/').EndsWith(address, StringComparison.OrdinalIgnoreCase);

    private static Task WriteAsync(HttpContext context, ReviewProblemDetails problem)
    {
        context.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/problem+json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(problem, Json));
    }
}
