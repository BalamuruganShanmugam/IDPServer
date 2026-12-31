using BoldIdp.Application.Ai;
using BoldIdp.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Numbers, errors, health and the AI settings (SV-HOSTING AC-4, AC-15).</summary>
public sealed class MonitoringTests
{
    [Fact]
    public async Task An_uploaded_document_appears_in_the_numbers()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        await Steps.UploadAsync(app, admin);
        var monitoring = app.Idp.Monitoring;

        Assert.Contains(await monitoring.GetPipelineAsync(admin), s => s.Count > 0);
        Assert.NotNull(await monitoring.GetSummaryAsync(admin));
        Assert.NotNull(await monitoring.GetOverviewAsync(admin));
        Assert.NotEmpty(await monitoring.GetSchemaHealthAsync(admin));
        Assert.NotNull(await monitoring.GetErrorsAsync(admin));
        Assert.Contains(',', (await monitoring.ExportErrorsAsync(admin)).Csv);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => monitoring.GetTimeseriesAsync(admin, "nonsense"));
    }

    [Fact]
    public async Task Health_says_which_part_is_not_ready()
    {
        await using var app = await TestApp.StartAsync();

        // A new database is created in the first seconds; until then it is reported as not reachable, as in the server.
        var health = await Steps.WaitForAsync(async () => await app.Idp.Health.CheckAsync() is { Status: not "Unhealthy" } ready ? ready : null);

        // In memory there is no database to check.
        string[] database = TestDatabase.Provider is null ? [] : ["database"];
        Assert.Equal([.. database, "processing-worker", "review-placeholders", "storage", "syncfusion"], health.Checks.Select(c => c.Name).Order());
        Assert.Equal("Healthy", health.Checks.Single(c => c.Name == "processing-worker").Status);
        Assert.True(health.Status is "Healthy" or "Degraded", string.Join("; ", health.Checks.Select(c => $"{c.Name} {c.Status}: {c.Description}")));
    }

    [Fact]
    public async Task Ai_settings_are_saved_without_giving_the_key_back()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());

        var saved = await app.Idp.Ai.SaveSettingsAsync(admin, new SaveAiSettingsRequest(false, "OpenAI", null, null, "gpt-4o", "made-up-key-1234"));

        Assert.DoesNotContain("made-up-key-1234", System.Text.Json.JsonSerializer.Serialize(saved), StringComparison.Ordinal);
        Assert.Equal("gpt-4o", (await app.Idp.Ai.GetSettingsAsync(admin)).Model);
        Assert.Empty(await app.Idp.Ai.GetUsageAsync(admin));
        Assert.NotEmpty((await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Ai.SaveSettingsAsync(admin, new SaveAiSettingsRequest(true, "NoSuchProvider", null, null, null, null)))).Errors);
    }
}
