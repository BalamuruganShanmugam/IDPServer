using System.Net;
using BoldIdp.Application.Ai;

namespace BoldIdp.UnitTests.Ai;

/// <summary>Records every request and answers with the next queued result (default: {"ok":true}).</summary>
internal sealed class FakeAiClient : IAiClient
{
    private readonly Queue<AiCompletionResult> _results = new();

    public List<(AiConnection Connection, AiJsonRequest Request)> Calls { get; } = new();

    public FakeAiClient Returns(AiCompletionResult result)
    {
        _results.Enqueue(result);
        return this;
    }

    public Task<AiCompletionResult> CompleteJsonAsync(AiConnection connection, AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add((connection, request));
        return Task.FromResult(_results.Count > 0 ? _results.Dequeue() : AiCompletionResult.Ok("""{"ok":true}""", 12, 3));
    }

    private AiModelListResult _models = AiModelListResult.Ok([]);

    public List<AiConnection> ModelCalls { get; } = new();

    public FakeAiClient ModelsReturn(AiModelListResult result)
    {
        _models = result;
        return this;
    }

    public Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken = default)
    {
        ModelCalls.Add(connection);
        return Task.FromResult(_models);
    }
}

internal sealed class FixedAiClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 9, 30, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Answers HTTP requests from a script and keeps what was sent.</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _steps = new();

    public List<(HttpRequestMessage Request, string Body)> Sent { get; } = new();

    public ScriptedHandler Then(HttpStatusCode status, string body, Action<HttpResponseMessage>? configure = null)
    {
        _steps.Enqueue((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            configure?.Invoke(response);
            return Task.FromResult(response);
        });
        return this;
    }

    public ScriptedHandler ThenHang()
    {
        _steps.Enqueue(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });
        return this;
    }

    public ScriptedHandler ThenNetworkError()
    {
        _steps.Enqueue((_, _) => throw new HttpRequestException("connection refused"));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Add((request, body));
        if (_steps.Count == 0) throw new InvalidOperationException("No scripted response left.");
        return await _steps.Dequeue()(request, cancellationToken);
    }
}

internal sealed class SingleHttpClientFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    public SingleHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

    public string? LastName { get; private set; }

    public HttpClient CreateClient(string name)
    {
        LastName = name;
        return new HttpClient(_handler, disposeHandler: false);
    }
}
