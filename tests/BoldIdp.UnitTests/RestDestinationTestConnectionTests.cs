using System.Net;
using BoldIdp.Application.Abstractions;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class RestDestinationTestConnectionTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpMethod> Methods { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class NoSecrets : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default) => Task.FromResult("s3cret");
    }

    private const string Url = "https://203.0.113.10/hook";

    private static RestTestRequest Request(string url = Url) => new(url, "None", string.Empty, new Dictionary<string, string>());

    private static async Task<(RestDeliveryResult Result, StubHandler Handler)> Run(Func<HttpRequestMessage, HttpResponseMessage> respond, string url = Url)
    {
        var handler = new StubHandler(respond);
        var result = await new RestDestinationDispatcher(new Factory(handler), new NoSecrets()).TestAsync(Guid.NewGuid(), Request(url));
        return (result, handler);
    }

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    [Fact]
    public async Task Reachable_endpoint_passes_with_a_head_request_only()
    {
        var (result, handler) = await Run(_ => Status(HttpStatusCode.OK));
        Assert.True(result.Success);
        Assert.Equal([HttpMethod.Head], handler.Methods);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "404")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task Error_status_fails_with_the_status_code(HttpStatusCode code, string text)
    {
        var (result, _) = await Run(_ => Status(code));
        Assert.False(result.Success);
        Assert.Contains(text, result.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Rejected_authentication_fails_as_reachable_but_rejected(HttpStatusCode code)
    {
        var (result, _) = await Run(_ => Status(code));
        Assert.False(result.Success);
        Assert.Contains("authentication was rejected", result.Message);
    }

    [Fact]
    public async Task Unreachable_host_fails()
    {
        var (result, _) = await Run(_ => throw new HttpRequestException("no route"));
        Assert.False(result.Success);
        Assert.Contains("invalid or unreachable", result.Message);
    }

    [Fact]
    public async Task Timeout_fails()
    {
        var (result, _) = await Run(_ => throw new TaskCanceledException());
        Assert.False(result.Success);
        Assert.Contains("did not answer in time", result.Message);
    }

    [Fact]
    public async Task Head_not_allowed_falls_back_to_get_and_never_mutates()
    {
        var (result, handler) = await Run(r => Status(r.Method == HttpMethod.Head ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.OK));
        Assert.True(result.Success);
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], handler.Methods);
        Assert.DoesNotContain(handler.Methods, m => m == HttpMethod.Post || m == HttpMethod.Put || m == HttpMethod.Patch || m == HttpMethod.Delete);
    }

    [Fact]
    public async Task Post_only_endpoint_answering_405_to_head_and_get_is_reachable()
    {
        var (result, handler) = await Run(_ => Status(HttpStatusCode.MethodNotAllowed));
        Assert.True(result.Success);
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], handler.Methods);
    }

    [Fact]
    public async Task Loopback_endpoint_is_blocked_without_a_request()
    {
        var (result, handler) = await Run(_ => Status(HttpStatusCode.OK), "http://127.0.0.1/hook");
        Assert.False(result.Success);
        Assert.Empty(handler.Methods);
    }
}
