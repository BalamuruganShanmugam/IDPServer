using System.Net;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

/// <summary>FEAT-0001 (ST-011): Monitor and Analytics endpoints over HTTP: shapes, Analytics.Read per role, 422 and CSV.</summary>
public sealed class MonitoringApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public MonitoringApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<(HttpResponseMessage Response, JsonElement Body)> GetAsync(string url, string? permissions = null)
    {
        var response = await _factory.CreateClient().SendAsync(Placeholder(HttpMethod.Get, url, permissions: permissions));
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 || response.Content.Headers.ContentType?.MediaType == "text/csv" ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<DocumentContext> SeedFailedAsync(string name, string message)
    {
        var document = new DocumentContext(DefaultTenant.Id, name, "application/pdf", 10, "bold-idp-web", null, "test", name)
        {
            StoragePath = "p",
            FileHash = "h",
            SchemaName = "Invoice Processing"
        };
        document.AddAudit(HistoryEventTypes.OcrFailed, metadata: new Dictionary<string, string> { [HistoryEventTypes.ErrorMetadata.Message] = message });
        document.TransitionTo(DocumentStatus.Failed);
        await _factory.Services.GetRequiredService<IDocumentRepository>().UpsertAsync(document);
        return document;
    }

    [Theory]
    [InlineData("/api/v1/analytics/summary")]
    [InlineData("/api/v1/analytics/summary?range=30d")]
    [InlineData("/api/v1/analytics/timeseries?metric=documents&range=7d")]
    [InlineData("/api/v1/analytics/timeseries?metric=throughput&range=6h&interval=hour")]
    [InlineData("/api/v1/analytics/corrections?range=7d&top=5")]
    [InlineData("/api/v1/analytics/sources?range=30d")]
    [InlineData("/api/v1/monitor/pipeline")]
    [InlineData("/api/v1/monitor/overview")]
    [InlineData("/api/v1/monitor/errors")]
    public async Task Endpoints_Answer_200_With_Analytics_Read(string url)
    {
        var (response, _) = await GetAsync(url, "Analytics.Read");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/analytics/timeseries")]
    [InlineData("/api/v1/analytics/corrections")]
    [InlineData("/api/v1/analytics/sources")]
    [InlineData("/api/v1/monitor/overview")]
    [InlineData("/api/v1/monitor/errors")]
    public async Task Endpoints_Answer_403_ProblemDetails_Without_Analytics_Read(string url)
    {
        var (response, body) = await GetAsync(url, "Review.Read");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(403, body.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("/api/v1/analytics/summary?range=1y", "range")]
    [InlineData("/api/v1/analytics/timeseries?metric=cost", "metric")]
    [InlineData("/api/v1/analytics/timeseries?range=6h&interval=day", "interval")]
    [InlineData("/api/v1/analytics/corrections?top=0", "top")]
    [InlineData("/api/v1/monitor/errors?level=fatal", "level")]
    [InlineData("/api/v1/monitor/errors?from=2026-11-02T00:00:00Z&to=2026-11-01T00:00:00Z", "from")]
    [InlineData("/api/v1/monitor/errors?format=xml", "format")]
    public async Task Bad_Values_Answer_422_ProblemDetails(string url, string field)
    {
        var (response, body) = await GetAsync(url, "Analytics.Read");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(field, body.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("/api/v1/analytics/summary")]
    [InlineData("/api/v1/monitor/pipeline")]
    public async Task Home_Endpoints_Need_Only_Sign_In(string url)
    {
        var (response, _) = await GetAsync(url, "Review.Read");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Pipeline_Returns_The_Seven_Stages_In_Order()
    {
        var (_, body) = await GetAsync("/api/v1/monitor/pipeline", "Analytics.Read");
        Assert.Equal(new[] { "Ingest", "OCR", "Classify", "Extract", "Validate", "Review", "Export" }, body.EnumerateArray().Select(s => s.GetProperty("stage").GetString()));
    }

    [Fact]
    public async Task Summary_Uses_Null_For_Metrics_Without_Data_And_Timeseries_Fills_Every_Bucket()
    {
        var (_, summary) = await GetAsync("/api/v1/analytics/summary", "Analytics.Read");
        Assert.True(summary.TryGetProperty("stpRate", out _));
        Assert.True(summary.TryGetProperty("estimatedReviewMinutes", out _));
        var (_, series) = await GetAsync("/api/v1/analytics/timeseries?metric=documents&range=30d", "Analytics.Read");
        Assert.Equal(30, series.GetProperty("points").GetArrayLength());
    }

    [Fact]
    public async Task Overview_Lists_Enabled_Schemas_And_The_Classifier_With_GeneratedAt()
    {
        var (_, body) = await GetAsync("/api/v1/monitor/overview", "Analytics.Read");
        var rows = body.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Contains(rows, r => r.GetProperty("kind").GetString() == "Process");
        Assert.Equal("Classification", rows[^1].GetProperty("kind").GetString());
        Assert.All(rows, r => Assert.Contains(r.GetProperty("health").GetString(), new[] { "Healthy", "Stuck" }));
        Assert.True(body.GetProperty("generatedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Error_Log_Searches_And_Exports_Escaped_Csv()
    {
        var marker = "mon-" + Guid.NewGuid().ToString("N")[..8];
        var document = await SeedFailedAsync("=cmd|" + marker + ".pdf", "engine " + marker);

        var (_, page) = await GetAsync($"/api/v1/monitor/errors?q={marker}", "Analytics.Read");
        var item = page.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(document.Id, item.GetProperty("transactionId").GetGuid());
        Assert.Equal("Error", item.GetProperty("event").GetString());
        Assert.Equal("OCR", item.GetProperty("step").GetString());

        var response = await _factory.CreateClient().SendAsync(Placeholder(HttpMethod.Get, $"/api/v1/monitor/errors?q={marker}&format=csv", permissions: "Analytics.Read"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("false", response.Headers.GetValues("X-Truncated").Single());
        var lines = (await response.Content.ReadAsStringAsync()).TrimEnd().Split("\r\n");
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Date,Transaction ID,", lines[0]);
        Assert.Contains(",'=cmd|" + marker + ".pdf,", lines[1]);
    }

    [Theory]
    [InlineData("TenantAdmin", HttpStatusCode.OK)]
    [InlineData("SchemaDesigner", HttpStatusCode.OK)]
    [InlineData("ProcessingSupervisor", HttpStatusCode.OK)]
    [InlineData("DocumentProcessor", HttpStatusCode.Forbidden)]
    [InlineData("ManualReviewOperator", HttpStatusCode.Forbidden)]
    public async Task Signed_In_Roles_Get_Monitor_And_Analytics_Only_When_Granted(string role, HttpStatusCode expected)
    {
        var client = _factory.CreateClient();
        var admin = await LoginTokenAsync(client);
        var email = UniqueEmail(role.ToLowerInvariant());
        await InviteAndAcceptAsync(_factory, client, admin, role + " user", email, role);
        var token = await LoginTokenAsync(client, email, NewUserPassword);

        Assert.Equal(expected, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/monitor/overview", token))).StatusCode);
        Assert.Equal(expected, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/analytics/sources", token))).StatusCode);
        // Home: every signed-in role reads its KPIs and pipeline.
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/analytics/summary", token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Authed(HttpMethod.Get, "/api/v1/monitor/pipeline", token))).StatusCode);
    }

    [Fact]
    public async Task Without_Sign_In_The_Api_Answers_401_ProblemDetails()
    {
        var response = await _factory.CreateClient().SendAsync(Authed(HttpMethod.Get, "/api/v1/monitor/pipeline", "not-a-token"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
