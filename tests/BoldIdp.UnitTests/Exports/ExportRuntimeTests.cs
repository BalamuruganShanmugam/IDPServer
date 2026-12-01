using System.Net;
using System.Text;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Exports.Connectors;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain.SchemaPackages;
using BoldIdp.Infrastructure.Connectors;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

public sealed class ExportRuntimeTests
{
    private sealed class EmptySource : ISchemaPackageSource
    {
        public IReadOnlyList<SchemaPackage> GetAll() => [];
        public SchemaPackage? FindByDocumentType(string documentType) => null;
        public SchemaPackage? FindBySchemaName(string schemaName) => null;
    }

    private static MappingEntryDefinition E(string schema, string target, MappingTransform t = MappingTransform.None, string? def = null, bool req = false, string? cond = null) =>
        new(schema, target, t, false, null, cond, def, req);

    private static MappingDefinition Api(params MappingEntryDefinition[] entries) =>
        new(MappingDestination.CustomApi, entries, new ApiConfigurationDefinition("https://example.com/api"));

    private static async Task<ExportMappingResolution> ResolveAsync(string? name, params MappingDefinition[] mappings)
    {
        var repo = new InMemorySchemaPackageRepository(new EmptySource());
        var fields = new[] { new FieldDefinition("Vendor", FieldDataType.String, true, null, null, null, 0), new FieldDefinition("Unmapped", FieldDataType.String, false, null, null, null, 1) };
        await repo.AddAsync(new SchemaPackage(
            new PackageMetadata(new PackageId("pkg-1"), new PackageVersion("3.0.0"), new SchemaVersion("1.0"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SchemaSource.System, true),
            "Invoice", "Invoice Processing", new SchemaDefinition("Invoice Processing", "Invoice", fields),
            new ClassifierDefinition(null, null, null, 0.7, null, null), new SchemaDocumentation(), mappings, Array.Empty<TestDefinition>()));
        return await new ExportMappingResolver(repo).ResolveAsync(name);
    }

    // ---------- resolver ----------

    [Fact]
    public async Task Resolver_Returns_Active_Mapping_Version_And_Destination()
    {
        var r = await ResolveAsync("Invoice Processing", Api(E("Vendor", "vendor")));
        Assert.True(r.IsValid);
        Assert.Equal("pkg-1:CustomApi", r.MappingId);
        Assert.Equal("3.0.0", r.MappingVersion);
        Assert.Equal(r.MappingId, r.DestinationId);
    }

    [Fact]
    public async Task Resolver_Unknown_Schema_Is_Blocking_MappingMissing()
    {
        var r = await ResolveAsync("Nope", Api(E("Vendor", "vendor")));
        Assert.False(r.IsValid);
        Assert.Equal(ExportMappingIssueCodes.MappingMissing, r.FailureCode);
    }

    [Fact]
    public async Task Resolver_Without_CustomApi_Is_Blocking_DestinationMissing()
    {
        var r = await ResolveAsync("Invoice Processing", new MappingDefinition(MappingDestination.SAP, [E("Vendor", "v")]));
        Assert.Equal(ExportMappingIssueCodes.DestinationMissing, r.FailureCode);
    }

    [Fact]
    public async Task Resolver_Two_Destinations_Is_Blocking_ConfigurationInvalid()
    {
        var r = await ResolveAsync("Invoice Processing", Api(E("Vendor", "a")), Api(E("Vendor", "b")));
        Assert.Equal(ExportMappingIssueCodes.ConfigurationInvalid, r.FailureCode);
    }

    [Theory]
    [InlineData(MappingTransform.Lookup)]
    [InlineData(MappingTransform.Custom)]
    [InlineData(MappingTransform.Uppercase)]
    public async Task Resolver_Unsupported_Transform_Is_MappingValidationFailure(MappingTransform t)
    {
        var r = await ResolveAsync("Invoice Processing", Api(E("Vendor", "vendor", t)));
        Assert.False(r.IsValid);
        Assert.Equal("MappingValidationFailure", r.FailureCode);
    }

    [Fact]
    public async Task Resolver_Conditional_Expression_Is_MappingValidationFailure()
    {
        var r = await ResolveAsync("Invoice Processing", Api(E("Vendor", "vendor", cond: "Vendor == 'x'")));
        Assert.Equal("MappingValidationFailure", r.FailureCode);
    }

    [Fact]
    public async Task Resolver_Warnings_Do_Not_Block()
    {
        var r = await ResolveAsync("Invoice Processing", Api(E("Vendor", "vendor"), E("Ghost", "ghost")));
        Assert.True(r.IsValid);
        Assert.Contains(r.Warnings, w => w.Code == ExportMappingIssueCodes.UnusedFieldMapping);
        Assert.Contains(r.Warnings, w => w.Code == ExportMappingIssueCodes.UnusedSourceField);
    }

    // ---------- payload builder ----------

    private static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string> { ["Vendor"] = "ACME", ["Empty"] = "" };

    [Fact]
    public void Builder_Direct_Mapping_And_Default_Produce_Final_Payload_With_Hash()
    {
        var r = new PayloadBuilder().Build(Api(E("Vendor", "vendor"), E("Empty", "memo", def: "n/a")), Values);
        Assert.True(r.Success);
        Assert.Equal("{\"memo\":\"n/a\",\"vendor\":\"ACME\"}", r.Snapshot);
        Assert.Equal(64, r.Hash.Length);
        Assert.Equal(r.Hash, new PayloadBuilder().Build(Api(E("Vendor", "vendor"), E("Empty", "memo", def: "n/a")), Values).Hash);
    }

    [Fact]
    public void Builder_Required_Missing_Fails_And_Optional_Missing_Warns()
    {
        var fail = new PayloadBuilder().Build(Api(E("Empty", "memo", req: true)), Values);
        Assert.False(fail.Success);
        Assert.Equal(ExportMappingIssueCodes.RequiredDestinationFieldMissing, fail.FailureCode);

        var ok = new PayloadBuilder().Build(Api(E("Vendor", "vendor"), E("Empty", "memo")), Values);
        Assert.True(ok.Success);
        Assert.Contains(ok.Issues, i => i.Code == ExportMappingIssueCodes.OptionalFieldMissing);
    }

    [Fact]
    public void Builder_Unsupported_Transform_Fails()
    {
        var r = new PayloadBuilder().Build(Api(E("Vendor", "vendor", MappingTransform.Lookup)), Values);
        Assert.False(r.Success);
        Assert.Equal("MappingValidationFailure", r.FailureCode);
    }

    // ---------- REST connector ----------

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await respond(request);
        }
    }

    private static ConnectorContext Ctx(string method = "POST", ConnectorCredentials? creds = null, IReadOnlyDictionary<string, string>? headers = null, TimeSpan? timeout = null) =>
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "corr-9", "https://example.com/api", method, "{\"a\":1}", headers, creds, timeout);

    private static RestDestinationConnector Connector(StubHandler h) => new(new HttpClient(h));

    [Fact]
    public void BuildRequest_Sets_Method_Json_Idempotency_Correlation_And_Headers()
    {
        var c = Connector(new StubHandler(_ => Task.FromResult(new HttpResponseMessage())));
        var req = c.BuildRequest(Ctx("put", headers: new Dictionary<string, string> { ["X-Custom"] = "1" }));
        Assert.Equal("PUT", req.Method);
        Assert.Equal("application/json", req.ContentType);
        Assert.Equal("11111111-2222-3333-4444-555555555555", req.Headers[RestDestinationConnector.IdempotencyKeyHeader]);
        Assert.Equal("corr-9", req.Headers[RestDestinationConnector.CorrelationIdHeader]);
        Assert.Equal("1", req.Headers["X-Custom"]);
    }

    [Fact]
    public void BuildRequest_Bearer_And_Basic_Authentication()
    {
        var c = Connector(new StubHandler(_ => Task.FromResult(new HttpResponseMessage())));
        Assert.Equal("Bearer tok", c.BuildRequest(Ctx(creds: new(ConnectorAuthentication.Bearer, Token: "tok"))).Headers["Authorization"]);
        var basic = c.BuildRequest(Ctx(creds: new(ConnectorAuthentication.Basic, Username: "u", Password: "p"))).Headers["Authorization"];
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p")), basic);
    }

    [Fact]
    public void ValidateConfiguration_Rejects_Http_BadMethod_ReservedHeader_And_MissingSecrets()
    {
        var c = Connector(new StubHandler(_ => Task.FromResult(new HttpResponseMessage())));
        Assert.Empty(c.ValidateConfiguration(Ctx()));
        Assert.NotEmpty(c.ValidateConfiguration(Ctx() with { EndpointUrl = "http://example.com" }));
        Assert.NotEmpty(c.ValidateConfiguration(Ctx("PATCH")));
        Assert.NotEmpty(c.ValidateConfiguration(Ctx(headers: new Dictionary<string, string> { ["Authorization"] = "x" })));
        Assert.NotEmpty(c.ValidateConfiguration(Ctx(creds: new(ConnectorAuthentication.Bearer))));
        Assert.Throws<ArgumentException>(() => c.BuildRequest(Ctx("DELETE")));
    }

    [Fact]
    public async Task Execute_Sends_Request_Over_Http()
    {
        var h = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("ok") }));
        var c = Connector(h);
        var resp = await c.ExecuteAsync(c.BuildRequest(Ctx(creds: new(ConnectorAuthentication.Bearer, Token: "tok"))));
        Assert.Equal(201, resp.StatusCode);
        Assert.Equal(HttpMethod.Post, h.Last!.Method);
        Assert.Equal("{\"a\":1}", h.LastBody);
        Assert.Equal("Bearer tok", h.Last.Headers.Authorization!.ToString());
        Assert.Equal("corr-9", h.Last.Headers.GetValues(RestDestinationConnector.CorrelationIdHeader).Single());
    }

    [Fact]
    public async Task Execute_Timeout_And_Network_Error_Are_Reported()
    {
        var c = new RestDestinationConnector(new HttpClient(new HangingHandler()));
        var timedOut = await c.ExecuteAsync(c.BuildRequest(Ctx(timeout: TimeSpan.FromMilliseconds(50))));
        Assert.True(timedOut.TimedOut);

        var down = Connector(new StubHandler(_ => throw new HttpRequestException("boom")));
        var net = await down.ExecuteAsync(down.BuildRequest(Ctx()));
        Assert.Null(net.StatusCode);
        Assert.False(net.TimedOut);
    }

    [Theory]
    [InlineData(200, true, null, false)]
    [InlineData(201, true, null, false)]
    [InlineData(400, false, "ConnectorFailure", false)]
    [InlineData(401, false, "AuthenticationFailure", false)]
    [InlineData(403, false, "AuthenticationFailure", false)]
    [InlineData(404, false, "ConnectorFailure", false)]
    [InlineData(429, false, "ConnectorFailure", true)]
    [InlineData(500, false, "ConnectorFailure", true)]
    public void ParseResponse_Maps_Status_Codes(int status, bool success, string? code, bool retryable)
    {
        var r = Connector(new StubHandler(_ => Task.FromResult(new HttpResponseMessage()))).ParseResponse(new ConnectorResponse(status, "body", false, TimeSpan.FromMilliseconds(5)));
        Assert.Equal(success, r.Success);
        Assert.Equal(code, r.FailureCode);
        Assert.Equal(retryable, r.Retryable);
        Assert.Equal(status, r.ResponseCode);
    }

    [Fact]
    public void ParseResponse_Timeout_And_Unreachable_Are_Retryable()
    {
        var c = Connector(new StubHandler(_ => Task.FromResult(new HttpResponseMessage())));
        var t = c.ParseResponse(new ConnectorResponse(null, "", true, TimeSpan.Zero));
        Assert.Equal("Timeout", t.FailureCode);
        Assert.True(t.Retryable);
        var u = c.ParseResponse(new ConnectorResponse(null, "", false, TimeSpan.Zero, "HttpRequestException"));
        Assert.Equal("DestinationUnavailable", u.FailureCode);
        Assert.True(u.Retryable);
    }

    [Fact]
    public async Task CredentialProvider_Returns_None_For_Unknown_And_Hides_Secrets_In_ToString()
    {
        var p = new InMemoryConnectorCredentialProvider();
        Assert.Equal(ConnectorAuthentication.None, (await p.GetAsync("x")).Scheme);
        p.Set("x", new(ConnectorAuthentication.Bearer, Token: "secret"));
        var c = await p.GetAsync("x");
        Assert.Equal(ConnectorAuthentication.Bearer, c.Scheme);
        Assert.DoesNotContain("secret", c.ToString());
    }
}
