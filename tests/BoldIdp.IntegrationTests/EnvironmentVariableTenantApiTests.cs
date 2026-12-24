using System.Net;
using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Integrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

/// <summary>Work item 0001: environment variables belong to the signed-in user's organisation; nothing in a request can choose another one.</summary>
public sealed class EnvironmentVariableTenantApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Variables = "/api/v1/integrations/environment-variables";
    private readonly WebApplicationFactory<Program> _factory;
    private readonly CapturingAiClient _ai = new();
    private readonly CapturingRest _rest = new();

    public EnvironmentVariableTenantApiTests(WebApplicationFactory<Program> factory) => _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
    {
        s.AddSingleton<IAiClient>(_ai);
        s.AddSingleton<IRestDestinationDispatcher>(_rest);
    }));

    [Fact]
    public async Task A_variable_created_in_the_app_works_as_the_AI_key()
    {
        var client = _factory.CreateClient();
        var token = await LoginTokenAsync(client);
        var name = await CreateAsync(client, token, "key-from-variable");

        var test = await client.SendAsync(Authed(HttpMethod.Post, "/api/v1/ai/settings/test", token,
            new { enabled = true, provider = "OpenAI", model = "m", apiKey = "env:" + name, masking = "On" }));

        var body = await test.Content.ReadAsStringAsync();
        Assert.True(test.StatusCode == HttpStatusCode.OK, body);
        Assert.True(JsonDocument.Parse(body).RootElement.GetProperty("success").GetBoolean(), body);
        Assert.Equal("key-from-variable", _ai.Key);
        Assert.DoesNotContain("key-from-variable", body);
    }

    [Fact]
    public async Task A_tenant_header_does_not_choose_the_organisation_of_a_variable()
    {
        var client = _factory.CreateClient();
        var token = await LoginTokenAsync(client);
        var own = await CreateAsync(client, token, "own");
        var withHeader = await CreateAsync(client, token, "with-header", Guid.NewGuid());

        var plain = await ListAsync(client, token);
        var other = await ListAsync(client, token, Guid.NewGuid());

        Assert.Contains(own, plain);
        Assert.Contains(withHeader, plain);
        Assert.Equal(plain, other);
    }

    [Fact]
    public async Task A_tenant_header_does_not_choose_whose_secret_a_destination_test_uses()
    {
        var client = _factory.CreateClient();
        var token = await LoginTokenAsync(client);
        var name = await CreateAsync(client, token, "s3cret");
        var body = new { destinationType = "RESTWebhook", configurationJson = JsonSerializer.Serialize(new { url = "https://erp.example.test", authType = "bearer", secretRef = "env:" + name }) };

        foreach (var header in new Guid?[] { null, Guid.NewGuid() })
        {
            var response = await client.SendAsync(WithTenant(Authed(HttpMethod.Post, "/api/v1/integrations/destinations/test", token, body), header));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(2, _rest.Tenants.Count);
        Assert.Single(_rest.Tenants.Distinct());
        using var scope = _factory.Services.CreateScope();
        Assert.Equal("s3cret", await scope.ServiceProvider.GetRequiredService<BoldIdp.Application.Abstractions.ISecretResolver>().ResolveSecretAsync(_rest.Tenants[0], "env:" + name));
    }

    private static async Task<string> CreateAsync(HttpClient client, string token, string value, Guid? tenant = null)
    {
        var name = "T_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var created = await client.SendAsync(WithTenant(Authed(HttpMethod.Post, Variables, token, new { name, value }), tenant));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return name;
    }

    private static async Task<string[]> ListAsync(HttpClient client, string token, Guid? tenant = null)
    {
        var list = await JsonAsync(await client.SendAsync(WithTenant(Authed(HttpMethod.Get, Variables, token), tenant)));
        var items = list.ValueKind == JsonValueKind.Array ? list : list.GetProperty("data");
        return items.EnumerateArray().Select(v => v.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    private static HttpRequestMessage WithTenant(HttpRequestMessage request, Guid? tenant)
    {
        if (tenant is { } id) request.Headers.Add("X-Tenant-Id", id.ToString());
        return request;
    }

    private sealed class CapturingAiClient : IAiClient
    {
        public string? Key { get; private set; }

        public Task<AiCompletionResult> CompleteJsonAsync(AiConnection connection, AiJsonRequest request, CancellationToken cancellationToken = default)
        {
            Key = connection.ApiKey;
            return Task.FromResult(AiCompletionResult.Ok("""{"ok":true}""", 1, 1));
        }
    }

    private sealed class CapturingRest : IRestDestinationDispatcher
    {
        public List<Guid> Tenants { get; } = [];

        public Task<RestDeliveryResult> SendAsync(Guid tenantId, RestDeliveryRequest request, CancellationToken cancellationToken = default) => Record(tenantId);

        public Task<RestDeliveryResult> TestAsync(Guid tenantId, RestTestRequest request, CancellationToken cancellationToken = default) => Record(tenantId);

        private Task<RestDeliveryResult> Record(Guid tenantId)
        {
            Tenants.Add(tenantId);
            return Task.FromResult(new RestDeliveryResult(true, 200, "ok"));
        }
    }
}
