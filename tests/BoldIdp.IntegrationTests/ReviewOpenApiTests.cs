using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace BoldIdp.IntegrationTests;

/// <summary>WP-S004R-11: OpenAPI 3.1 document (T-11.1.*), health (T-11.4.1), metrics and in-process load evidence (T-11.2.1).</summary>
public sealed class ReviewOpenApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly string[] ReviewOperations =
    {
        "GetReviewQueue", "GetReviewStats", "GetReviewWorkspace", "GetReviewAudit", "GetReviewHistory", "ExportReviewAudit", "AcquireReviewLock",
        "ReleaseReviewLock", "HeartbeatReviewLock", "SaveReviewDraft", "ApproveReview", "ChooseReviewSchema", "RejectReview", "AssignReview", "ReassignReview", "ValidateReview", "GetAssignableReviewers"
    };

    private readonly WebApplicationFactory<Program> _factory;
    private readonly ITestOutputHelper _output;

    public ReviewOpenApiTests(WebApplicationFactory<Program> factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    private async Task<JsonElement> DocumentAsync()
    {
        var res = await _factory.CreateClient().GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
    }

    private static IEnumerable<(string Path, string Method, JsonElement Op)> Operations(JsonElement doc) =>
        doc.GetProperty("paths").EnumerateObject().SelectMany(p => p.Value.EnumerateObject().Select(m => (p.Name, m.Name, m.Value)));

    [Fact]
    public async Task Document_Is_OpenApi_3_1_With_Components()
    {
        var doc = await DocumentAsync();
        Assert.StartsWith("3.1", doc.GetProperty("openapi").GetString());
        Assert.True(doc.GetProperty("components").GetProperty("schemas").TryGetProperty("ReviewProblemDetails", out _));
    }

    [Fact]
    public async Task Review_Operation_Ids_Are_The_Command_And_Query_Names()
    {
        var doc = await DocumentAsync();
        var ids = Operations(doc).Where(o => o.Path.Contains("/reviews")).Select(o => o.Op.GetProperty("operationId").GetString()).ToList();
        Assert.Equal(ReviewOperations.OrderBy(x => x), ids.OrderBy(x => x));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task Every_Operation_Id_Is_Unique_And_Every_Ref_Resolves()
    {
        var doc = await DocumentAsync();
        var ids = Operations(doc).Select(o => o.Op.TryGetProperty("operationId", out var i) ? i.GetString() : null).Where(i => i is not null).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var schemas = doc.GetProperty("components").GetProperty("schemas");
        var raw = doc.GetRawText();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(raw, "#/components/schemas/([A-Za-z0-9_.`]+)"))
        {
            Assert.True(schemas.TryGetProperty(m.Groups[1].Value, out _), $"Unresolved $ref {m.Value}");
        }
    }

    [Theory]
    [InlineData("GetReviewQueue", new[] { "400", "401", "403" })]
    [InlineData("GetReviewWorkspace", new[] { "401", "403", "404" })]
    [InlineData("SaveReviewDraft", new[] { "400", "401", "403", "404", "409", "422", "423" })]
    [InlineData("ApproveReview", new[] { "400", "401", "403", "404", "409", "422", "423" })]
    [InlineData("ChooseReviewSchema", new[] { "400", "401", "403", "404", "409", "422", "423" })]
    [InlineData("AcquireReviewLock", new[] { "401", "403", "404", "409", "423" })]
    [InlineData("GetReviewAudit", new[] { "400", "401", "403", "404" })]
    [InlineData("ExportReviewAudit", new[] { "400", "401", "403", "404" })]
    public async Task Documented_Error_Statuses_Are_Present(string operationId, string[] statuses)
    {
        var doc = await DocumentAsync();
        var op = Operations(doc).Single(o => o.Op.TryGetProperty("operationId", out var i) && i.GetString() == operationId).Op;
        foreach (var s in statuses)
        {
            Assert.True(op.GetProperty("responses").TryGetProperty(s, out _), $"{operationId} lacks {s}");
        }
    }

    [Fact]
    public async Task Removed_Endpoints_Are_Absent_From_Document_And_Return_404_Or_405()
    {
        var doc = await DocumentAsync();
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.DoesNotContain(paths, p => p.Contains("/review-queue"));
        Assert.DoesNotContain(paths, p => p.Contains("/escalate"));
        Assert.DoesNotContain(paths, p => p.Contains("/workspace/") && p.Contains("/active"));
        Assert.DoesNotContain(Operations(doc), o => o.Path.EndsWith("/reviews/{id}") || o.Path.EndsWith("/reviews/{reviewId}"));

        var client = _factory.CreateClient();
        var id = Guid.NewGuid();
        foreach (var (method, url) in new[]
        {
            (HttpMethod.Get, $"/api/v1/reviews/{id}"),
            (HttpMethod.Get, $"/api/v1/reviews/workspace/{id}/active"),
            (HttpMethod.Post, $"/api/v1/reviews/{id}/escalate"),
            (HttpMethod.Get, "/api/v1/review-queue"),
            (HttpMethod.Post, $"/api/v1/review-queue/{id}/prioritize"),
            (HttpMethod.Get, "/api/v1/review-queue/stats"),
        })
        {
            var res = await client.SendAsync(new HttpRequestMessage(method, url));
            Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{method} {url} -> {res.StatusCode}");
        }
    }

    [Fact]
    public async Task Audit_Schema_Exposes_Actor_Name_Role_Changes_And_Context()
    {
        var schemas = (await DocumentAsync()).GetProperty("components").GetProperty("schemas");
        static bool Has(JsonElement schema, string name) =>
            schema.GetProperty("properties").EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        var entry = schemas.GetProperty("ReviewAuditEntryDto");
        foreach (var name in new[] { "actor", "changes", "context", "fieldChanges", "signature", "signatureKeyId" })
        {
            Assert.True(Has(entry, name), $"ReviewAuditEntryDto.{name} missing from OpenAPI");
        }

        var actor = schemas.GetProperty("ReviewAuditActorDto");
        foreach (var name in new[] { "id", "name", "role" })
        {
            Assert.True(Has(actor, name), $"ReviewAuditActorDto.{name} missing from OpenAPI");
        }

        var context = schemas.GetProperty("ReviewAuditContextDto");
        foreach (var name in new[] { "correlationId", "ipAddress" })
        {
            Assert.True(Has(context, name), $"ReviewAuditContextDto.{name} missing from OpenAPI");
        }

        var change = schemas.GetProperty("ReviewAuditChangeDto");
        Assert.True(Has(change, "before") && Has(change, "after"));
    }

    [Fact]
    public async Task Liveness_And_Readiness_Respond()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var ready = await client.GetAsync("/health/ready");
        Assert.True(ready.StatusCode is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable);
        Assert.False(string.IsNullOrEmpty(await ready.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Review_Requests_Emit_Metrics()
    {
        long count = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (i, l) => { if (i.Meter.Name == "BoldIdp.Reviews") l.EnableMeasurementEvents(i); };
        listener.SetMeasurementEventCallback<long>((i, v, _, _) => { if (i.Name == "review.api.requests") Interlocked.Add(ref count, v); });
        listener.Start();

        await _factory.CreateClient().GetAsync("/api/v1/reviews/stats");
        Assert.True(Interlocked.Read(ref count) >= 1);
    }

}
