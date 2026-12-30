using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Work item 0001: deleting a destination says how many exports wait for it and stops them.</summary>
public sealed class DeleteDestinationApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Destinations = "/api/v1/integrations/destinations";
    private readonly WebApplicationFactory<Program> _factory;

    public DeleteDestinationApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task Waiting_exports_are_counted_and_stop_when_the_destination_is_deleted()
    {
        var destination = await _factory.Services.GetRequiredService<IIntegrationDestinationRepository>().CreateAsync(new IntegrationDestination
        {
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = $"Delete me {Guid.NewGuid():N}",
            DestinationType = IntegrationDestinationType.RESTWebhook,
            ConfigurationJson = "{\"url\":\"https://erp.example.com\"}",
            IsEnabled = false,
        });
        var jobs = _factory.Services.GetRequiredService<IExportJobRepository>();
        var job = ExportJob.CreatePending(Guid.NewGuid(), "s", "m", "1", destination.Id.ToString(), "corr", "{}", "h", "u", DateTimeOffset.UtcNow);
        await jobs.SaveAsync(job);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, $"{Destinations}/{destination.Id}/waiting-exports", "Integrations.Read")).StatusCode);
        var body = JsonDocument.Parse(await (await SendAsync(HttpMethod.Get, $"{Destinations}/{destination.Id}/waiting-exports")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, (body.TryGetProperty("data", out var data) ? data : body).GetProperty("count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"{Destinations}/{destination.Id}")).StatusCode);
        var stopped = (await jobs.GetAsync(job.Id))!;
        Assert.Equal((ExportStatus.FailedPermanent, "Destination was deleted"), (stopped.Status, stopped.FailureReason));
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, $"/api/v1/exports/{job.Id}/retry", "Review.Manage")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"{Destinations}/{destination.Id}/waiting-exports")).StatusCode);
    }

    [Fact]
    public async Task A_change_made_from_an_old_copy_is_refused_and_changes_nothing()
    {
        var destinations = _factory.Services.GetRequiredService<IIntegrationDestinationRepository>();
        var name = $"Change me {Guid.NewGuid():N}";
        var destination = await destinations.CreateAsync(new IntegrationDestination
        {
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = name,
            DestinationType = IntegrationDestinationType.RESTWebhook,
            ConfigurationJson = "{\"url\":\"https://erp.example.com\"}",
            IsEnabled = false,
        });
        var version = destination.Version;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"{Destinations}/{destination.Id}", body: new { name = name + " first", version })).StatusCode);
        var second = await SendAsync(HttpMethod.Put, $"{Destinations}/{destination.Id}", body: new { name = name + " second", version });

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("Someone else changed this destination", await second.Content.ReadAsStringAsync());
        Assert.Equal(name + " first", (await destinations.GetByIdAsync(destination.Id, destination.TenantId))!.Name);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string permissions = "Integrations.Read,Integrations.Manage", object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-Tenant-Id", "11111111-1111-1111-1111-111111111111");
        request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return _factory.CreateClient().SendAsync(request);
    }
}
