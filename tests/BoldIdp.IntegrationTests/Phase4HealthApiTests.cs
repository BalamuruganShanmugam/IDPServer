using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Phase 4 through the real host: the worker really starts and the details endpoint reports the new checks. /health/ready itself is unchanged.</summary>
public sealed class Phase4HealthApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public Phase4HealthApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Health_Details_Report_The_Worker_And_The_Syncfusion_Configuration()
    {
        var client = _factory.CreateClient();
        HttpResponseMessage? response = null;
        JsonElement entries = default;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            response = await client.GetAsync("/health/details");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            entries = doc.RootElement.Clone();
            if (entries.TryGetProperty("entries", out var e) && e.TryGetProperty("processing-worker", out var w) && w.GetProperty("description").GetString()!.Contains("running"))
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.NotNull(response);
        var all = entries.GetProperty("entries");
        Assert.True(all.TryGetProperty("syncfusion", out var syncfusion), "the syncfusion check is registered");
        Assert.True(all.TryGetProperty("processing-worker", out var worker), "the processing-worker check is registered");
        Assert.Contains("running", worker.GetProperty("description").GetString());
        Assert.Equal("Healthy", worker.GetProperty("status").GetString());
        Assert.NotEqual("Healthy", syncfusion.GetProperty("status").GetString());
        Assert.True(syncfusion.GetProperty("data").TryGetProperty("licenseState", out var state));
        Assert.Contains(state.GetString(), new[] { "NotConfigured", "Invalid", "Unavailable", "Valid" });
    }

    [Fact]
    public async Task Readiness_Keeps_Its_Plain_Text_Body_So_Existing_Probes_Are_Unaffected()
    {
        var response = await _factory.CreateClient().GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains(body, new[] { "Healthy", "Degraded", "Unhealthy" });
        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
}
