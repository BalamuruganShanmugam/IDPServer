using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Reading integration settings needs Integrations.Read, and no response returns a stored password, key or token.</summary>
public sealed class IntegrationSecretExposureApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Destinations = "/api/v1/integrations/destinations";
    private const string Sources = "/api/v1/integrations/sources";
    private const string Read = "Integrations.Read";
    private const string ReadAndManage = "Integrations.Read,Integrations.Manage";
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly FakeSftp _sftp = new();
    private readonly WebApplicationFactory<Program> _factory;

    public IntegrationSecretExposureApiTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ISftpDestinationDispatcher>(_sftp)));

    [Theory]
    [InlineData(Destinations)]
    [InlineData(Destinations + "/by-type/SFTP")]
    [InlineData(Destinations + "/11111111-2222-3333-4444-555555555555")]
    [InlineData(Destinations + "/11111111-2222-3333-4444-555555555555/inbox")]
    [InlineData(Destinations + "/preview-documents")]
    [InlineData(Destinations + "/preview-documents/11111111-2222-3333-4444-555555555555")]
    [InlineData(Destinations + "/supported-types")]
    [InlineData(Destinations + "/supported-delivery-modes")]
    [InlineData(Sources)]
    [InlineData(Sources + "/by-type/SFTP")]
    [InlineData(Sources + "/11111111-2222-3333-4444-555555555555")]
    [InlineData(Sources + "/supported-types")]
    [InlineData(Sources + "/supported-auth-methods")]
    public async Task Reads_Require_Integrations_Read(string url)
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Get, url, null, "Documents.Upload"))).StatusCode);
        Assert.Contains((await client.SendAsync(Request(HttpMethod.Get, url, null, Read))).StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound });
    }

    [Fact]
    public async Task Destination_Responses_Say_A_Secret_Is_Saved_But_Never_Return_It()
    {
        var client = _factory.CreateClient();
        var create = await client.SendAsync(Request(HttpMethod.Post, Destinations, new
        {
            name = $"SFTP {Guid.NewGuid():N}",
            destinationType = "SFTP",
            authMethod = "SSHKey",
            credentialRef = "EnvironmentVariable",
            credentialPath = "",
            deliveryMode = "OnApproval",
            configurationJson = Sftp("TOPSECRET-key", "TOPSECRET-phrase"),
        }));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = Data(await create.Content.ReadAsStringAsync()).GetProperty("id").GetGuid();

        var bodies = new List<string> { await create.Content.ReadAsStringAsync() };
        foreach (var url in new[] { Destinations, $"{Destinations}/{id}", $"{Destinations}/by-type/SFTP" })
            bodies.Add(await (await client.SendAsync(Request(HttpMethod.Get, url))).Content.ReadAsStringAsync());
        var update = await client.SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { notes = "n", version = 1 }));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        bodies.Add(await update.Content.ReadAsStringAsync());

        Assert.All(bodies, body => Assert.DoesNotContain("TOPSECRET", body));
        var one = Data(bodies[2]);
        Assert.Equal(new[] { "passphrase", "secret" }, Saved(one));
        Assert.Equal("sftp.example.com", JsonDocument.Parse(one.GetProperty("configurationJson").GetString()!).RootElement.GetProperty("host").GetString());
    }

    [Fact]
    public async Task Custom_Header_Values_Are_Hidden_And_Environment_References_Stay_Visible()
    {
        var id = await SeedDestinationAsync(IntegrationDestinationType.RESTWebhook,
            """{"url":"https://api.example.com","authType":"API Key (Header)","secret":"env:ERP_KEY","headers":"{\"X-Partner\":\"TOPSECRET-header\"}"}""");
        var body = await (await _factory.CreateClient().SendAsync(Request(HttpMethod.Get, $"{Destinations}/{id}"))).Content.ReadAsStringAsync();

        Assert.DoesNotContain("TOPSECRET", body);
        Assert.Contains("env:ERP_KEY", body);
        Assert.Contains("X-Partner", body);
        Assert.Equal(new[] { "headers.X-Partner" }, Saved(Data(body)));
    }

    [Fact]
    public async Task Source_Responses_Never_Return_A_Stored_Secret_And_Saving_Keeps_It()
    {
        var sources = _factory.Services.GetRequiredService<IIntegrationSourceRepository>();
        var source = await sources.CreateAsync(new IntegrationSource
        {
            TenantId = Tenant,
            Name = $"S3 {Guid.NewGuid():N}",
            SourceType = IntegrationSourceType.SFTP,
            ConfigurationJson = """{"bucket":"b","auth":{"accessKeyId":"AKIA1","secretAccessKey":"TOPSECRET-s3"}}""",
        });
        var client = _factory.CreateClient();

        var get = await (await client.SendAsync(Request(HttpMethod.Get, $"{Sources}/{source.Id}"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("TOPSECRET", get);
        Assert.Equal(new[] { "auth.secretAccessKey" }, Saved(Data(get)));

        var put = await client.SendAsync(Request(HttpMethod.Put, $"{Sources}/{source.Id}",
            new { configurationJson = """{"bucket":"b2","auth":{"accessKeyId":"AKIA1","secretAccessKey":""}}""", version = source.Version }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.DoesNotContain("TOPSECRET", await put.Content.ReadAsStringAsync());
        var stored = (await sources.GetByIdAsync(source.Id, Tenant))!.ConfigurationJson;
        Assert.Contains("TOPSECRET-s3", stored);
        Assert.Contains("b2", stored);
    }

    [Fact]
    public async Task Saving_And_Testing_Without_Reentering_Uses_The_Saved_Secret()
    {
        var id = await SeedDestinationAsync(IntegrationDestinationType.SFTP, Sftp("old-key", "old-phrase"));
        var client = _factory.CreateClient();
        var blank = Sftp("", "");

        await client.SendAsync(Request(HttpMethod.Post, $"{Destinations}/{id}/test-connection", new { overrideConfigurationJson = blank }));
        Assert.Equal(("old-key", "old-phrase"), (_sftp.Last!.SecretReference, _sftp.Last.Passphrase));

        foreach (var action in new[] { "test", "sample" })
        {
            _sftp.Last = null;
            await client.SendAsync(Request(HttpMethod.Post, $"{Destinations}/{action}", new { destinationType = "SFTP", configurationJson = blank, destinationId = id }));
            Assert.Equal(("old-key", "old-phrase"), (_sftp.Last!.SecretReference, _sftp.Last.Passphrase));
        }

        var put = await client.SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = blank, version = 1 }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(("old-key", "old-phrase"), (_sftp.Last!.SecretReference, _sftp.Last.Passphrase));
        Assert.Contains("old-key", await StoredAsync(id));
    }

    [Fact]
    public async Task A_New_Secret_Replaces_The_Saved_One_And_Its_Passphrase()
    {
        var id = await SeedDestinationAsync(IntegrationDestinationType.SFTP, Sftp("old-key", "old-phrase"));
        await _factory.CreateClient().SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = Sftp("new-key", ""), version = 1 }));
        var stored = await StoredAsync(id);
        Assert.Contains("new-key", stored);
        Assert.DoesNotContain("old-", stored);
    }

    [Fact]
    public async Task Changing_The_Authentication_Method_Does_Not_Reuse_The_Saved_Secret()
    {
        var id = await SeedDestinationAsync(IntegrationDestinationType.SFTP, Sftp("old-key", "old-phrase"));
        await _factory.CreateClient().SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = Sftp("", "", "Password"), version = 1 }));
        Assert.DoesNotContain("old-", await StoredAsync(id));
    }

    [Theory]
    [InlineData("host", "attacker.example.com")]
    [InlineData("port", "2222")]
    [InlineData("username", "someone-else")]
    public async Task A_Saved_Secret_Is_Never_Used_For_A_Changed_Address_Or_User(string setting, string value)
    {
        var id = await SeedDestinationAsync(IntegrationDestinationType.SFTP, Sftp("old-key", "old-phrase"));
        var client = _factory.CreateClient();
        var changed = With(Sftp("", ""), setting, value);

        var calls = new[]
        {
            Request(HttpMethod.Post, $"{Destinations}/{id}/test-connection", new { overrideConfigurationJson = changed }),
            Request(HttpMethod.Post, $"{Destinations}/test", new { destinationType = "SFTP", configurationJson = changed, destinationId = id }),
            Request(HttpMethod.Post, $"{Destinations}/sample", new { destinationType = "SFTP", configurationJson = changed, destinationId = id }),
            Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = changed, version = 1 }),
        };
        foreach (var call in calls)
        {
            var response = await client.SendAsync(call);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("again", body);
            Assert.DoesNotContain("old-", body);
        }

        Assert.Null(_sftp.Last);
        Assert.Contains("old-key", await StoredAsync(id));
        Assert.DoesNotContain(value, await StoredAsync(id));

        var entered = await client.SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = With(Sftp("new-key", ""), setting, value), version = 1 }));
        Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
        Assert.Equal(("new-key", (string?)null), (_sftp.Last!.SecretReference, _sftp.Last.Passphrase));
    }

    [Theory]
    [InlineData("RESTWebhook", """{"url":"https://a.example.com","authType":"Bearer Token","secret":"old-1"}""", """{"url":"https://b.example.com","authType":"Bearer Token","secret":""}""", "test")]
    [InlineData("RESTWebhook", """{"url":"https://a.example.com","authType":"OAuth 2.0 Client Credentials","tokenUrl":"https://t","clientId":"c","secret":"old-1"}""", """{"url":"https://a.example.com","authType":"OAuth 2.0 Client Credentials","tokenUrl":"https://u","clientId":"c","secret":""}""", "sample")]
    [InlineData("RESTWebhook", """{"url":"https://a.example.com","authType":"Basic Auth","basicUser":"ann","basicPass":"old-1","secret":"ann:old-1"}""", """{"url":"https://a.example.com","authType":"Basic Auth","basicUser":"bob","basicPass":"","secret":"bob:"}""", "test")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"old-1"}""", """{"server":"b","database":"d","user":"u","secret":""}""", "database/tables")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"old-1"}""", """{"server":"b","database":"d","user":"u","secret":""}""", "database/inspect")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"old-1"}""", """{"server":"a","database":"d","user":"v","secret":""}""", "database/discover-columns")]
    public async Task Rest_And_Database_Destinations_Ask_For_The_Secret_Again(string type, string stored, string changed, string action)
    {
        var id = await SeedDestinationAsync(Enum.Parse<IntegrationDestinationType>(type), stored);
        var client = _factory.CreateClient();
        foreach (var call in new[]
        {
            Request(HttpMethod.Post, $"{Destinations}/{action}", new { destinationType = type, configurationJson = changed, destinationId = id, schemaName = "Invoice" }),
            Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = changed, version = 1 }),
        })
        {
            var response = await client.SendAsync(call);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Enter the saved password, key or token again", await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(stored, await StoredAsync(id));
    }

    [Theory]
    [InlineData("SFTP", """{"host":"a.example.com","username":"u","authType":"Password","secret":"env:PARTNER"}""", """{"host":"b.example.com","username":"u","authType":"Password","secret":"env:PARTNER"}""", "test")]
    [InlineData("RESTWebhook", """{"url":"https://a.example.com","authType":"Bearer Token","secret":"env:ERP"}""", """{"url":"https://b.example.com","authType":"API Key (Header)","secret":"env:ERP"}""", "sample")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"env:DB"}""", """{"server":"b","database":"d","user":"u","secret":"env:DB"}""", "database/tables")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"env:DB"}""", """{"server":"b","database":"d","user":"u","secret":"env:DB"}""", "database/inspect")]
    [InlineData("SqlDatabase", """{"server":"a","database":"d","user":"u","secret":"env:DB"}""", """{"server":"a","database":"d","user":"v","secret":"env:DB"}""", "database/discover-columns")]
    public async Task A_Saved_Environment_Reference_Must_Be_Chosen_Again_For_A_Changed_Address(string type, string stored, string changed, string action)
    {
        var id = await SeedDestinationAsync(Enum.Parse<IntegrationDestinationType>(type), stored);
        var client = _factory.CreateClient();
        foreach (var call in new[]
        {
            Request(HttpMethod.Post, $"{Destinations}/{action}", new { destinationType = type, configurationJson = changed, destinationId = id, schemaName = "Invoice" }),
            Request(HttpMethod.Post, $"{Destinations}/{id}/test-connection", new { overrideConfigurationJson = changed }),
            Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = changed, version = 1 }),
        })
        {
            var response = await client.SendAsync(call);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Enter the saved password, key or token again", await response.Content.ReadAsStringAsync());
        }

        Assert.Null(_sftp.Last);
        Assert.Equal(stored, await StoredAsync(id));

        var put = await client.SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = changed, secretsEnteredAgain = true, version = 1 }));
        if (type == "RESTWebhook")
        {
            // Saving a REST destination also checks the endpoint, which does not exist here; only the secret refusal must be gone.
            Assert.DoesNotContain("again", await put.Content.ReadAsStringAsync());
            return;
        }

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(changed, await StoredAsync(id));
    }

    [Fact]
    public async Task A_Source_With_A_Changed_Address_Asks_For_The_Secret_Again()
    {
        const string stored = """{"host":"a","username":"u","password":"old-1"}""";
        var sources = _factory.Services.GetRequiredService<IIntegrationSourceRepository>();
        var source = await sources.CreateAsync(new IntegrationSource { TenantId = Tenant, Name = $"S {Guid.NewGuid():N}", SourceType = IntegrationSourceType.SFTP, ConfigurationJson = stored });
        var put = await _factory.CreateClient().SendAsync(Request(HttpMethod.Put, $"{Sources}/{source.Id}",
            new { configurationJson = """{"host":"b","username":"u","password":""}""", version = source.Version }));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(stored, (await sources.GetByIdAsync(source.Id, Tenant))!.ConfigurationJson);
    }

    [Theory]
    [InlineData("192.0.2.2", 1, "u")]
    [InlineData("192.0.2.1", 2, "u")]
    [InlineData("192.0.2.1", 1, "v")]
    public async Task An_Sftp_Source_With_A_Changed_Address_Asks_For_The_Password_Again(string host, int port, string username)
    {
        const string url = "/api/v1/sftp-sources";
        var client = _factory.CreateClient();
        var name = $"Sftp {Guid.NewGuid():N}";
        object Body(string h, int p, string u, string? password, string? id = null) => new
        {
            id,
            name,
            host = h,
            port = p,
            username = u,
            authMethod = "Password",
            password,
            sourceFolder = "/in",
            afterImport = "Leave",
            pollIntervalMinutes = 5,
            enabled = false,
        };
        var created = await client.SendAsync(Request(HttpMethod.Post, url, Body("192.0.2.1", 1, "u", "old-1")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = Data(await created.Content.ReadAsStringAsync()).GetProperty("id").GetString();

        foreach (var call in new[] { Request(HttpMethod.Post, $"{url}/test", Body(host, port, username, null, id)), Request(HttpMethod.Put, $"{url}/{id}", Body(host, port, username, null, id)) })
        {
            var response = await client.SendAsync(call);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("again", await response.Content.ReadAsStringAsync());
        }

        var same = await client.SendAsync(Request(HttpMethod.Put, $"{url}/{id}", Body("192.0.2.1", 1, "u", null, id)));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
    }

    [Fact]
    public async Task A_Password_Or_Token_Inside_A_Url_Is_Hidden_And_Kept()
    {
        const string stored = """{"mode":"local-inbox","url":"https://user:TOPSECRET1@a.example.com/hook?sig=TOPSECRET2&api-version=1"}""";
        var id = await SeedDestinationAsync(IntegrationDestinationType.RESTWebhook, stored);
        var client = _factory.CreateClient();
        var body = await (await client.SendAsync(Request(HttpMethod.Get, $"{Destinations}/{id}"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("TOPSECRET", body);
        Assert.Contains("api-version=1", body);

        var put = await client.SendAsync(Request(HttpMethod.Put, $"{Destinations}/{id}", new { configurationJson = Data(body).GetProperty("configurationJson").GetString(), version = 1 }));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Contains("TOPSECRET1", await StoredAsync(id));
        Assert.Contains("TOPSECRET2", await StoredAsync(id));
    }

    private static string With(string json, string name, string value)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        node[name] = value;
        return node.ToJsonString();
    }

    private static string Sftp(string secret, string passphrase, string authType = "SSH Key") =>
        JsonSerializer.Serialize(new Dictionary<string, string> { ["host"] = "sftp.example.com", ["port"] = "22", ["username"] = "u", ["authType"] = authType, ["destDir"] = "/in", ["secret"] = secret, ["passphrase"] = passphrase });

    private async Task<Guid> SeedDestinationAsync(IntegrationDestinationType type, string configurationJson) =>
        (await _factory.Services.GetRequiredService<IIntegrationDestinationRepository>().CreateAsync(new IntegrationDestination
        {
            TenantId = Tenant,
            Name = $"D {Guid.NewGuid():N}",
            DestinationType = type,
            ConfigurationJson = configurationJson,
        })).Id;

    private async Task<string> StoredAsync(Guid id) =>
        (await _factory.Services.GetRequiredService<IIntegrationDestinationRepository>().GetByIdAsync(id, Tenant))!.ConfigurationJson;

    private static string[] Saved(JsonElement item) =>
        item.GetProperty("savedSecrets").EnumerateArray().Select(x => x.GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null, string permissions = ReadAndManage)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static JsonElement Data(string json)
    {
        var root = JsonDocument.Parse(json).RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) && d.ValueKind != JsonValueKind.Null ? d : root;
    }

    private sealed class FakeSftp : ISftpDestinationDispatcher
    {
        public SftpTarget? Last { get; set; }

        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Done(target);

        public Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Done(target);

        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default) => Done(request.Target);

        private Task<SftpResult> Done(SftpTarget target)
        {
            Last = target;
            return Task.FromResult(new SftpResult(true, "ok", []));
        }
    }
}
