using System.Net;
using BoldIdp.Application.Ai;
using BoldIdp.Domain.Ai;
using BoldIdp.Infrastructure.Ai;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

public sealed class SyncfusionAiClientTests
{
    private const string Key = "sk-test-key-123456";
    private const string Answer = """{"choices":[{"message":{"role":"assistant","content":"{\"ok\":true}"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""";

    private static readonly AiJsonRequest Request = AiSettingsService.TestRequest;

    private static AiConnection Azure(string deployment = "dep") =>
        new(AiProvider.AzureOpenAI, "https://contoso.openai.azure.com", deployment, string.Empty, Key);

    private static string Error(string message) => "{\"error\":{\"message\":\"" + message + "\"}}";

    private static SyncfusionAiClient Client(ScriptedHandler handler) => new(handler);

    [Fact]
    public async Task Azure_call_returns_the_JSON_and_the_SDK_token_counts()
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.OK, Answer);

        var result = await Client(handler).CompleteJsonAsync(Azure(), Request);

        Assert.True(result.Success);
        Assert.Equal("""{"ok":true}""", result.Json);
        Assert.Equal(10, result.InputTokens);
        Assert.Equal(2, result.OutputTokens);
        var (sent, body) = Assert.Single(handler.Sent);
        Assert.Contains("/openai/deployments/dep/", sent.RequestUri!.AbsolutePath);
        Assert.Contains("api-version=2024-10-21", sent.RequestUri.Query);
        Assert.True(sent.Headers.Contains("api-key"));
        Assert.Contains("\"json_schema\"", body);
        Assert.Contains("\"strict\":true", body);
        Assert.Contains("connection_test", body);
    }

    [Fact]
    public async Task A_rejected_key_is_an_auth_failure_without_the_key_in_the_message()
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key " + Key + "\"}}");

        var result = await Client(handler).CompleteJsonAsync(Azure(), Request);

        Assert.False(result.Success);
        Assert.Equal(AiFailure.Auth, result.Failure);
        Assert.Equal("Invalid API key.", result.Message);
        Assert.DoesNotContain(Key, result.Message);
    }

    [Fact]
    public async Task A_missing_deployment_is_not_configured_and_makes_no_request()
    {
        var handler = new ScriptedHandler();

        var result = await Client(handler).CompleteJsonAsync(Azure(deployment: " "), Request);

        Assert.Equal(AiFailure.NotConfigured, result.Failure);
        Assert.Equal(AiSettingsMessages.EnterDeployment, result.Message);
        Assert.Empty(handler.Sent);
    }

    [Theory]
    [InlineData(AiProvider.Ollama)]
    [InlineData(AiProvider.FoundryLocal)]
    public async Task A_local_provider_with_a_bad_URL_is_not_configured(AiProvider provider)
    {
        var result = await Client(new ScriptedHandler()).CompleteJsonAsync(new AiConnection(provider, "not a url", string.Empty, "m", string.Empty), Request);

        Assert.Equal(AiFailure.NotConfigured, result.Failure);
        Assert.Equal(AiSettingsMessages.InvalidServerUrl, result.Message);
    }

    [Fact]
    public async Task OpenAI_call_sends_the_model_and_the_bearer_key()
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.OK, Answer);

        var result = await Client(handler).CompleteJsonAsync(new AiConnection(AiProvider.OpenAI, string.Empty, string.Empty, "gpt-4.1", Key), Request);

        Assert.True(result.Success);
        var (sent, body) = Assert.Single(handler.Sent);
        Assert.Equal("api.openai.com", sent.RequestUri!.Host);
        Assert.Equal("Bearer", sent.Headers.Authorization?.Scheme);
        Assert.Contains("\"gpt-4.1\"", body);
    }

    private const string GeminiAnswer = """{"candidates":[{"content":{"role":"model","parts":[{"text":"{\"ok\":true}"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":2}}""";
    private const string AnthropicAnswer = """{"id":"m","type":"message","role":"assistant","content":[{"type":"text","text":"{\"ok\":true}"}],"stop_reason":"end_turn","usage":{"input_tokens":10,"output_tokens":2}}""";

    [Theory]
    [InlineData(AiProvider.AzureOpenAI, "https://contoso.openai.azure.com", Answer)]
    [InlineData(AiProvider.OpenAI, "", Answer)]
    [InlineData(AiProvider.Gemini, "", GeminiAnswer)]
    [InlineData(AiProvider.Anthropic, "", AnthropicAnswer)]
    [InlineData(AiProvider.FoundryLocal, "http://localhost:5273", Answer)]
    public async Task Every_provider_is_asked_with_temperature_zero(AiProvider provider, string url, string answer)
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.OK, answer);

        await Client(handler).CompleteJsonAsync(new AiConnection(provider, url, "dep", "some-model", Key), Request);

        Assert.Matches("\"temperature\":0(\\.0)?[,}]", Assert.Single(handler.Sent).Body);
    }

    [Theory]
    [InlineData("Unsupported value: 'temperature' does not support 0 with this model. Only the default (1) value is supported.")]
    [InlineData("Unsupported parameter: 'temperature' is not supported with this model.")]
    [InlineData("`temperature` is deprecated for this model.")]
    public async Task A_model_that_refuses_the_temperature_is_asked_again_without_it(string refusal)
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.BadRequest, Error(refusal)).Then(HttpStatusCode.OK, Answer).Then(HttpStatusCode.OK, Answer).Then(HttpStatusCode.OK, Answer);
        var client = Client(handler);

        Assert.True((await client.CompleteJsonAsync(Azure(), Request)).Success);
        // The next call to the same model does not try again; another model is asked with the setting.
        Assert.True((await client.CompleteJsonAsync(Azure(), Request)).Success);
        Assert.True((await client.CompleteJsonAsync(Azure("other"), Request)).Success);

        Assert.Equal([true, false, false, true], handler.Sent.Select(s => s.Body.Contains("temperature", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_model_that_refuses_the_request_for_another_reason_is_not_asked_again()
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.BadRequest, Error("Invalid schema for response_format.")).Then(HttpStatusCode.OK, Answer);

        Assert.Equal(AiFailure.InvalidResponse, (await Client(handler).CompleteJsonAsync(Azure(), Request)).Failure);
        Assert.Single(handler.Sent);
    }

    // Restored for the Syncfusion client: the removed HTTP client had the same tests (retry, timeout, network error, cancel).

    [Fact]
    public async Task Waits_as_long_as_the_service_asks_after_too_many_requests_then_succeeds()
    {
        var handler = new ScriptedHandler()
            .Then(HttpStatusCode.TooManyRequests, Error("slow down"), r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(2)))
            .Then(HttpStatusCode.OK, Answer);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = await Client(handler).CompleteJsonAsync(Azure(), Request);

        Assert.True(result.Success);
        Assert.Equal(2, handler.Sent.Count);
        // The SDK's own wait is a random time up to 1 s, so 1.9 s can only come from Retry-After.
        Assert.True(watch.ElapsedMilliseconds >= 1900, $"Retried after {watch.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, AiFailure.RateLimited, "Too many requests. Try again later.")]
    [InlineData(HttpStatusCode.InternalServerError, AiFailure.ServerError, "The AI service is not available right now.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, AiFailure.ServerError, "The AI service is not available right now.")]
    public async Task Gives_up_after_three_attempts(HttpStatusCode status, AiFailure failure, string message)
    {
        var handler = new ScriptedHandler();
        for (var i = 0; i < 4; i++) handler.Then(status, Error("not now"));

        var result = await Client(handler).CompleteJsonAsync(Azure(), Request);

        Assert.Equal(failure, result.Failure);
        Assert.Equal(message, result.Message);
        Assert.Equal(3, handler.Sent.Count);
    }

    [Fact]
    public async Task A_server_error_is_retried_and_the_next_answer_is_used()
    {
        var handler = new ScriptedHandler().Then(HttpStatusCode.BadGateway, "").Then(HttpStatusCode.OK, Answer);

        Assert.True((await Client(handler).CompleteJsonAsync(Azure(), Request)).Success);
        Assert.Equal(2, handler.Sent.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task An_error_that_a_retry_cannot_fix_is_sent_once(HttpStatusCode status)
    {
        var handler = new ScriptedHandler().Then(status, Error("no")).Then(HttpStatusCode.OK, Answer);

        Assert.False((await Client(handler).CompleteJsonAsync(Azure(), Request)).Success);
        Assert.Single(handler.Sent);
    }

    [Fact]
    public async Task A_network_error_is_retried_then_reported()
    {
        var handler = new ScriptedHandler();
        for (var i = 0; i < 40; i++) handler.ThenNetworkError();

        var result = await Client(handler).CompleteJsonAsync(Azure(), Request);

        Assert.Equal(AiFailure.Network, result.Failure);
        Assert.Equal("Could not reach the AI service. Check the server URL.", result.Message);
        Assert.Equal(3, handler.Sent.Count);
    }

    [Fact]
    public async Task Times_out_on_every_attempt_then_reports_it()
    {
        var handler = new ScriptedHandler().ThenHang().ThenHang().ThenHang().ThenHang();

        var result = await new SyncfusionAiClient(handler, timeoutMs: 50).CompleteJsonAsync(Azure(), Request);

        Assert.Equal(AiFailure.Timeout, result.Failure);
        Assert.Equal("Timed out.", result.Message);
        Assert.Equal(3, handler.Sent.Count);
    }

    [Fact]
    public async Task A_cancelled_call_stops_at_once_and_is_not_reported_as_an_AI_failure()
    {
        var handler = new ScriptedHandler().ThenHang().ThenHang();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).CompleteJsonAsync(Azure(), Request, cancel.Token));
        Assert.Single(handler.Sent);
    }
}
