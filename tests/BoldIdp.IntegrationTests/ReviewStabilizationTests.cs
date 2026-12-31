using System.Net;
using System.Text.Json;
using BoldIdp.Api.Middlewares;
using BoldIdp.Application.Reviews;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Creation;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Domain.Reviews;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.IntegrationTests;

public sealed class ReviewStabilizationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewStabilizationTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<System.Security.Claims.ClaimsPrincipal> AuthenticateAsync(string? permissions)
    {
        using var scope = _factory.Services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        if (permissions is not null)
        {
            context.Request.Headers["X-User-Permissions"] = permissions;
        }

        var result = await context.AuthenticateAsync("Placeholder");
        Assert.True(result.Succeeded);
        return result.Principal!;
    }

    // ---- R1 permission claims ----

    [Fact]
    public async Task Placeholder_identity_receives_every_review_permission_and_all_policies_succeed()
    {
        var principal = await AuthenticateAsync(null);
        var granted = principal.FindAll(ReviewPermissions.ClaimType).Select(c => c.Value).ToList();
        Assert.Equal(ReviewPermissions.All.OrderBy(x => x), granted.OrderBy(x => x));

        var authorization = _factory.Services.GetRequiredService<IAuthorizationService>();
        foreach (var permission in ReviewPermissions.All)
        {
            Assert.True((await authorization.AuthorizeAsync(principal, null, permission)).Succeeded, permission);
        }
    }

    [Fact]
    public async Task Narrowed_permission_header_grants_only_requested_known_permissions()
    {
        var principal = await AuthenticateAsync("Review.Read, Bogus.Permission");
        var authorization = _factory.Services.GetRequiredService<IAuthorizationService>();

        Assert.True((await authorization.AuthorizeAsync(principal, null, ReviewPermissions.Read)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(principal, null, ReviewPermissions.Work)).Succeeded);
        Assert.Single(principal.FindAll(ReviewPermissions.ClaimType));
    }

    // ---- R2 DI ----

    [Fact]
    public void Review_services_resolve_from_the_application_container()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        Assert.NotNull(sp.GetRequiredService<ReviewTenantGuard>());
        Assert.NotNull(sp.GetRequiredService<IReviewerRoleLookup>());
        Assert.NotNull(sp.GetRequiredService<IReviewPrincipalResolver>());
        Assert.NotNull(sp.GetRequiredService<FluentValidation.IValidator<BoldIdp.Application.Reviews.Queue.GetReviewQueueQuery>>());
        Assert.NotNull(sp.GetRequiredService<IExtractionSchemaService>());
        Assert.NotNull(sp.GetRequiredService<ITenantReviewConfigurationProvider>());
        Assert.NotNull(sp.GetRequiredService<IRequestHandler<CreateReviewCommand, CreateReviewResult>>());
        Assert.NotNull(sp.GetRequiredService<INotificationHandler<ExtractionCompletedNotification>>());
    }

    // ---- R3 ProblemDetails pipeline ----

    private static async Task<(HttpContext Context, JsonElement Body)> RunAsync(string path, RequestDelegate next)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        await new ReviewProblemDetailsMiddleware(next, NullLogger<ReviewProblemDetailsMiddleware>.Instance).InvokeAsync(context);
        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return (context, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    [Theory]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not-found")]
    public async Task Bare_status_codes_on_review_routes_become_problem_details(int status, string type)
    {
        var (context, body) = await RunAsync("/api/v1/reviews/abc", c => { c.Response.StatusCode = status; return Task.CompletedTask; });

        Assert.Equal(status, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        Assert.EndsWith("/" + type, body.GetProperty("type").GetString());
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.Equal("/api/v1/reviews/abc", body.GetProperty("instance").GetString());
    }

    [Fact]
    public async Task Domain_and_validation_exceptions_map_to_409_422_423_and_500_without_leaking_detail()
    {
        var id = Guid.NewGuid();
        var cases = new (Exception Error, int Status)[]
        {
            (new ReviewConcurrencyException(), 409),
            (new ReviewDomainException(ReviewFailureKind.InvalidTransition, "bad state"), 409),
            (new ReviewUnprocessableException("unresolved", Array.Empty<BoldIdp.Application.Reviews.Contracts.ValidationErrorDto>()), 422),
            (new ReviewDomainException(ReviewFailureKind.LockNotHeld, "locked"), 423),
            (new InvalidOperationException("secret internals"), 500)
        };

        foreach (var (error, status) in cases)
        {
            var (context, body) = await RunAsync("/api/v1/reviews/" + id, _ => throw error);
            Assert.Equal(status, context.Response.StatusCode);
            Assert.StartsWith("application/problem+json", context.Response.ContentType);
            Assert.Equal(status, body.GetProperty("status").GetInt32());
            Assert.DoesNotContain("secret internals", body.GetRawText());
        }
    }

    [Fact]
    public async Task Non_review_routes_are_untouched()
    {
        var (context, body) = await RunAsync("/api/v1/documents/1", c => { c.Response.StatusCode = 404; return Task.CompletedTask; });
        Assert.Equal(404, context.Response.StatusCode);
        Assert.Equal(default, body);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync("/api/v1/documents/1", _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Unknown_review_route_returns_problem_json_through_the_real_pipeline()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/reviews/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.StartsWith("application/problem+json", response.Content.Headers.ContentType?.ToString());
    }

    // ---- R2 (WP-04) placeholder reporting ----

    [Fact]
    public async Task Readiness_reports_degraded_while_placeholder_review_dependencies_are_active()
    {
        var response = await _factory.CreateClient().GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal("Degraded", body);
        var placeholders = _factory.Services.GetServices<IPlaceholderReviewDependency>().Select(p => p.Name).ToList();
        Assert.Contains("PlaceholderExtractionSchemaService", placeholders);
        Assert.DoesNotContain(placeholders, name => name.Contains("ReviewerRoleLookup"));
    }

    [Fact]
    public async Task Liveness_stays_healthy()
    {
        var response = await _factory.CreateClient().GetAsync("/health/live");
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    // ---- R7 (WP-04) event contract ----

    [Fact]
    public async Task Publishing_the_notification_through_the_container_creates_a_review()
    {
        var tenant = Guid.NewGuid();
        var extraction = Guid.NewGuid();
        var evt = new ExtractionCompletedEvent(tenant, Guid.NewGuid(), extraction, "Invoice", null, null, 0.5m,
            Array.Empty<BoldIdp.Contracts.Documents.ExtractedFieldDto>(), Array.Empty<BoldIdp.Application.Reviews.Contracts.ValidationErrorDto>(), false, DateTime.UtcNow);

        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Publish(new ExtractionCompletedNotification(evt));

        var reviews = await scope.ServiceProvider.GetRequiredService<BoldIdp.Application.Abstractions.Repositories.IReviewRepository>().ListAsync(tenant);
        var review = Assert.Single(reviews);
        Assert.Equal(extraction, review.ExtractionId);
        Assert.Equal(ReviewReason.ClassificationUncertain, review.ReviewReason);
    }
}
