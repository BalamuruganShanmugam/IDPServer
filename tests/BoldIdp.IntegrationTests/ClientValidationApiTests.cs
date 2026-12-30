using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>The client validation contract is a translation over the stored rule model; stored packages keep their format.</summary>
public sealed class ClientValidationApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Base = "/api/v1/schema-packages";
    private readonly WebApplicationFactory<Program> _factory;

    public ClientValidationApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, string? ifMatch = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (ifMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null) req.Content = JsonContent.Create(body);
        return _factory.CreateClient().SendAsync(req);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    private async Task<(string Id, string Version)> InvoiceCopyAsync(string name)
    {
        var catalog = await JsonAsync(await SendAsync(HttpMethod.Get, Base));
        var invoice = catalog.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("source").GetString() == "System" && i.GetProperty("documentType").GetString() == "Invoice").GetProperty("id").GetString()!;
        var res = await SendAsync(HttpMethod.Post, $"{Base}/{invoice}/duplicate", new { schemaName = name });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var summary = (await JsonAsync(res)).GetProperty("summary");
        return (summary.GetProperty("id").GetString()!, summary.GetProperty("packageVersion").GetString()!);
    }

    [Fact]
    public async Task Client_validation_round_trips_and_is_stored_in_the_unchanged_rule_model()
    {
        var (id, version) = await InvoiceCopyAsync("Client Validation Roundtrip");

        var put = await SendAsync(HttpMethod.Put, $"{Base}/{id}/validation/client", new
        {
            rules = new[] { new { fieldName = "InvoiceNumber", required = true, validationType = "Regex", rule = "^INV-[0-9]+$", minimumConfidence = 90 } },
            // requireManualReview was removed; a caller that still sends it is not refused, and it is not kept.
            reviewSettings = new { requireManualReview = true, highlightFailedFields = true, blockExportOnValidationFailure = true }
        }, $"\"{version}\"");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var client = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/validation/client"));
        var rule = Assert.Single(client.GetProperty("rules").EnumerateArray());
        Assert.Equal("InvoiceNumber", rule.GetProperty("fieldName").GetString());
        Assert.True(rule.GetProperty("required").GetBoolean());
        Assert.Equal("Regex", rule.GetProperty("validationType").GetString());
        Assert.Equal("^INV-[0-9]+$", rule.GetProperty("rule").GetString());
        Assert.Equal(90, rule.GetProperty("minimumConfidence").GetInt32());
        var settings = client.GetProperty("reviewSettings");
        Assert.False(settings.TryGetProperty("requireManualReview", out _));
        Assert.True(settings.GetProperty("highlightFailedFields").GetBoolean());
        Assert.True(settings.GetProperty("blockExportOnValidationFailure").GetBoolean());

        // The stored (server) format is unchanged and still readable through the existing endpoint.
        var stored = (await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/validation"))).EnumerateArray().ToList();
        Assert.Equal(["required", "pattern"], stored.Select(r => r.GetProperty("ruleType").GetString()));
        Assert.Equal("^INV-[0-9]+$", stored[1].GetProperty("parameters").GetProperty("pattern").GetString());
    }

    [Fact]
    public async Task Invalid_client_rules_return_422_and_leave_the_package_unchanged()
    {
        var (id, version) = await InvoiceCopyAsync("Client Validation Invalid");

        var put = await SendAsync(HttpMethod.Put, $"{Base}/{id}/validation/client", new
        {
            rules = new[]
            {
                new { fieldName = "NoSuchField", required = false, validationType = "Regex", rule = "x", minimumConfidence = (int?)null },
                new { fieldName = "InvoiceNumber", required = false, validationType = "Fancy", rule = "x", minimumConfidence = (int?)null }
            }
        }, $"\"{version}\"");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, put.StatusCode);
        var body = await put.Content.ReadAsStringAsync();
        Assert.Contains("NoSuchField", body);
        Assert.Contains("Fancy", body);
        Assert.Empty((await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/validation"))).EnumerateArray());
    }

    [Fact]
    public async Task Saving_only_review_settings_keeps_existing_rules()
    {
        var (id, version) = await InvoiceCopyAsync("Client Validation Settings Only");
        var first = await SendAsync(HttpMethod.Put, $"{Base}/{id}/validation/client",
            new { rules = new[] { new { fieldName = "InvoiceNumber", required = true, validationType = "None", rule = "", minimumConfidence = (int?)null } } }, $"\"{version}\"");
        var nextVersion = (await JsonAsync(first)).GetProperty("summary").GetProperty("packageVersion").GetString();

        var second = await SendAsync(HttpMethod.Put, $"{Base}/{id}/validation/client",
            new { reviewSettings = new { blockExportOnValidationFailure = true } }, $"\"{nextVersion}\"");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var client = await JsonAsync(await SendAsync(HttpMethod.Get, $"{Base}/{id}/validation/client"));
        Assert.Single(client.GetProperty("rules").EnumerateArray());
        Assert.True(client.GetProperty("reviewSettings").GetProperty("blockExportOnValidationFailure").GetBoolean());
    }
}
