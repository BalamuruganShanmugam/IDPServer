using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Work item 0001: a person accepts the host key of a new SFTP server; a saved destination without one records it.</summary>
public sealed class SftpDestinationHostKeyApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Destinations = "/api/v1/integrations/destinations";
    private const string KeyA = "SHA256:AAAA";
    private const string KeyB = "SHA256:BBBB";
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly Server _server = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public SftpDestinationHostKeyApiTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ISftpDestinationDispatcher>(_server)));
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task A_new_destination_is_saved_only_with_an_accepted_key()
    {
        var test = await SendAsync(HttpMethod.Post, $"{Destinations}/test", new { destinationType = "SFTP", configurationJson = Config() });
        var shown = await DataAsync(test);
        Assert.Equal((KeyA, "Unknown"), (shown.GetProperty("hostKey").GetString(), shown.GetProperty("hostKeyStatus").GetString()));
        Assert.NotEqual("Success", shown.GetProperty("result").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Destinations, New(Config()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, Destinations, New(Config(key: KeyB)))).StatusCode);
        var created = await SendAsync(HttpMethod.Post, Destinations, New(Config(key: KeyA)));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_changed_host_or_key_must_be_accepted_again()
    {
        var id = await SeedAsync(Config(key: KeyA));
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(id, Config(host: "other.example.com"))).StatusCode);

        _server.Key = KeyB;
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(id, Config())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(id, Config(key: KeyB))).StatusCode);
        Assert.Equal(KeyB, (await StoredAsync(id))["hostKeyFingerprint"]);
    }

    [Fact]
    public async Task Testing_a_saved_destination_without_a_key_records_it_for_confirmation()
    {
        var id = await SeedAsync(Config());
        Assert.Equal("Success", (await DataAsync(await SendAsync(HttpMethod.Post, $"{Destinations}/{id}/test-connection", new { }))).GetProperty("result").GetString());
        var stored = await StoredAsync(id);
        Assert.Equal((KeyA, "true"), (stored["hostKeyFingerprint"], stored["hostKeyRecordedAutomatically"]));

        // Confirmed: the edit sends the key without the marker.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(id, Config(key: KeyA))).StatusCode);
        Assert.False((await StoredAsync(id)).ContainsKey("hostKeyRecordedAutomatically"));
    }

    [Fact]
    public async Task An_edit_that_was_open_while_the_key_was_recorded_keeps_the_key()
    {
        var id = await SeedAsync(Config());
        await SendAsync(HttpMethod.Post, $"{Destinations}/{id}/test-connection", new { });
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(id, Config())).StatusCode);
        var stored = await StoredAsync(id);
        Assert.Equal((KeyA, "true"), (stored["hostKeyFingerprint"], stored["hostKeyRecordedAutomatically"]));
    }

    private static string Config(string host = "sftp.example.com", string? key = null)
    {
        var c = new Dictionary<string, string> { ["host"] = host, ["port"] = "22", ["username"] = "u", ["authType"] = "Password", ["destDir"] = "/in", ["secret"] = "pw" };
        if (key is not null) c["hostKeyFingerprint"] = key;
        return JsonSerializer.Serialize(c);
    }

    private static object New(string configurationJson) => new
    {
        name = $"SFTP {Guid.NewGuid():N}",
        destinationType = "SFTP",
        authMethod = "SSHKey",
        credentialRef = "EnvironmentVariable",
        credentialPath = "",
        deliveryMode = "OnApproval",
        configurationJson,
    };

    private async Task<HttpResponseMessage> PutAsync(Guid id, string configurationJson) =>
        await SendAsync(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson, version = (await FindAsync(id)).Version });

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object body)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Permissions", "Integrations.Read,Integrations.Manage");
        return await _client.SendAsync(request);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
    }

    private async Task<Guid> SeedAsync(string configurationJson) =>
        (await _factory.Services.GetRequiredService<IIntegrationDestinationRepository>().CreateAsync(new IntegrationDestination
        {
            TenantId = Tenant,
            Name = $"D {Guid.NewGuid():N}",
            DestinationType = IntegrationDestinationType.SFTP,
            ConfigurationJson = configurationJson,
        })).Id;

    private async Task<IntegrationDestination> FindAsync(Guid id) =>
        (await _factory.Services.GetRequiredService<IIntegrationDestinationRepository>().GetByIdAsync(id, Tenant))!;

    private async Task<Dictionary<string, string>> StoredAsync(Guid id) => DestinationOperationsService.ParseConfig((await FindAsync(id)).ConfigurationJson);

    /// <summary>A server with one host key, deciding about it the way the real dispatcher does.</summary>
    private sealed class Server : ISftpDestinationDispatcher
    {
        public string Key { get; set; } = KeyA;

        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Connect(target);

        public Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Connect(target);

        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default) => Connect(request.Target);

        private Task<SftpResult> Connect(SftpTarget target) => Task.FromResult(SftpHostKeys.Problem(target, Key) is { } problem
            ? new SftpResult(false, problem.Message, [], Key, problem.Status)
            : new SftpResult(true, "ok", [], Key));
    }
}
