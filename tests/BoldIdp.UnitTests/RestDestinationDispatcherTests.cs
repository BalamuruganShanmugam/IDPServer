using System.Net;
using BoldIdp.Application.Abstractions;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class RestDestinationDispatcherTests
{
    private static readonly BoldIdp.Application.Integrations.RestHostPolicy Hosts = new(Microsoft.Extensions.Options.Options.Create(new BoldIdp.Application.Integrations.RestHostOptions()));

    private sealed class Handler : HttpMessageHandler
    {
        public HttpRequestMessage? Seen;
        public string? Body;
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status);
        }
    }

    private sealed class Factory(Handler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class Secrets : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken ct = default) =>
            secretReference == "env:MISSING" ? throw new InvalidOperationException("Referenced environment variable 'MISSING' was not found.") : Task.FromResult("tok123");
    }

    private static RestDeliveryRequest Req(string url, string format = "JSON", string secret = "env:ERP") =>
        new(url, "POST", format, "Bearer Token", secret, new Dictionary<string, string>(), new Dictionary<string, object?> { ["invoiceNumber"] = "INV-1" });

    [Fact]
    public async Task Sends_json_with_bearer_secret()
    {
        var h = new Handler();
        var result = await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req("https://api.example.com/v1"));
        Assert.True(result.Success);
        Assert.Equal("Bearer", h.Seen!.Headers.Authorization!.Scheme);
        Assert.Equal("tok123", h.Seen.Headers.Authorization.Parameter);
        Assert.Contains("INV-1", h.Body);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Always_posts_even_when_another_method_is_stored(string stored)
    {
        var h = new Handler();
        await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req("https://api.example.com/v1") with { Method = stored });
        Assert.Equal(HttpMethod.Post, h.Seen!.Method);
    }

    [Fact]
    public async Task Sends_xml_when_requested()
    {
        var h = new Handler();
        await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req("https://api.example.com/v1", "XML"));
        Assert.Contains("<invoiceNumber>INV-1</invoiceNumber>", h.Body);
    }

    [Theory]
    [InlineData("http://localhost/x")]
    [InlineData("http://127.0.0.1/x")]
    [InlineData("http://10.0.0.5/x")]
    [InlineData("http://169.254.169.254/x")]
    [InlineData("ftp://example.com/x")]
    public async Task Blocks_unsafe_targets(string url)
    {
        var h = new Handler();
        var result = await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req(url));
        Assert.False(result.Success);
        Assert.Null(h.Seen);
    }

    [Fact]
    public async Task Reports_missing_secret_without_sending()
    {
        var h = new Handler();
        var result = await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req("https://api.example.com", secret: "env:MISSING"));
        Assert.False(result.Success);
        Assert.Contains("MISSING", result.Message);
        Assert.Null(h.Seen);
    }

    [Fact]
    public async Task Reports_failure_status()
    {
        var h = new Handler { Status = HttpStatusCode.InternalServerError };
        var result = await new RestDestinationDispatcher(new Factory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), Req("https://api.example.com"));
        Assert.False(result.Success);
        Assert.Equal(500, result.StatusCode);
    }

    private sealed class TokenHandler : HttpMessageHandler
    {
        public List<(Uri? Url, string? Auth, string Body)> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.RequestUri, request.Headers.Authorization?.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return request.RequestUri!.Host == "login.example.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"abc\"}") }
                : new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class TokenFactory(TokenHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    [Fact]
    public async Task Oauth_client_credentials_fetches_a_token_and_sends_it_as_bearer()
    {
        var h = new TokenHandler();
        var request = Req("https://api.example.com/v1") with { AuthType = RestDestinationDispatcher.OAuthClientCredentials, TokenUrl = "https://login.example.com/token", ClientId = "bold" };
        var result = await new RestDestinationDispatcher(new TokenFactory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), request);

        Assert.True(result.Success);
        Assert.Equal(2, h.Calls.Count);
        Assert.Contains("grant_type=client_credentials", h.Calls[0].Body);
        Assert.Equal("Bearer abc", h.Calls[1].Auth);
    }

    [Theory]
    [InlineData("http://login.example.com/token", "bold")]
    [InlineData("https://10.0.0.5/token", "bold")]
    [InlineData("https://login.example.com/token", "")]
    public async Task Oauth_rejects_unsafe_or_incomplete_settings(string tokenUrl, string clientId)
    {
        var h = new TokenHandler();
        var request = Req("https://api.example.com/v1") with { AuthType = RestDestinationDispatcher.OAuthClientCredentials, TokenUrl = tokenUrl, ClientId = clientId };
        var result = await new RestDestinationDispatcher(new TokenFactory(h), new Secrets(), Hosts).SendAsync(Guid.NewGuid(), request);

        Assert.False(result.Success);
        Assert.Empty(h.Calls);
    }
}
