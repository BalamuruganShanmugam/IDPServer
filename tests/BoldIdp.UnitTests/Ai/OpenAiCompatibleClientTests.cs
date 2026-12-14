using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BoldIdp.Application.Ai;
using BoldIdp.Domain.Ai;
using BoldIdp.Infrastructure.Ai;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

public sealed class OpenAiCompatibleClientTests
{
    private const string Key = "sk-secret-abc123";
    private static readonly AiConnection OpenRouter = new(AiProvider.OpenRouter, "https://openrouter.ai/api/v1/", string.Empty, "vendor/model", Key);
    private static readonly AiConnection Custom = new(AiProvider.Custom, "http://10.0.0.5:8000/v1", string.Empty, "llama3", string.Empty);

    private static string Answer(string content, bool withUsage = true) => JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { role = "assistant", content } } },
        usage = withUsage ? new { prompt_tokens = 120, completion_tokens = 7 } : null,
    });

    private static string Error(string message) => JsonSerializer.Serialize(new { error = new { message } });

    private readonly ScriptedHandler _handler = new();
    private readonly List<TimeSpan> _delays = new();

    private OpenAiCompatibleClient Client(TimeSpan? timeout = null) =>
        new(new SingleHttpClientFactory(_handler), (wait, _) => { _delays.Add(wait); return Task.CompletedTask; }, timeout);

    [Fact]
    public async Task Sends_the_OpenAI_request_shape_with_a_strict_schema_and_bearer_key()
    {
        _handler.Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.True(result.Success);
        var (request, body) = Assert.Single(_handler.Sent);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal(new AuthenticationHeaderValue("Bearer", Key), request.Headers.Authorization);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("vendor/model", root.GetProperty("model").GetString());
        Assert.Equal(0, root.GetProperty("temperature").GetInt32());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("Connection test.", root.GetProperty("messages")[1].GetProperty("content").GetString());
        var format = root.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal(JsonValueKind.Object, format.GetProperty("json_schema").GetProperty("schema").ValueKind);
    }

    [Fact]
    public async Task OpenRouter_requests_always_ask_for_zero_data_retention()
    {
        _handler.Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));

        await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        using var doc = JsonDocument.Parse(_handler.Sent[0].Body);
        var provider = doc.RootElement.GetProperty("provider");
        Assert.True(provider.GetProperty("zdr").GetBoolean());
        Assert.Equal("deny", provider.GetProperty("data_collection").GetString());
        Assert.True(provider.GetProperty("require_parameters").GetBoolean());
    }

    [Fact]
    public async Task Other_providers_get_no_routing_block_and_no_key_header_when_keyless()
    {
        _handler.Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));

        await Client().CompleteJsonAsync(Custom, AiSettingsService.TestRequest);

        Assert.Equal("http://10.0.0.5:8000/v1/chat/completions", _handler.Sent[0].Request.RequestUri!.ToString());
        Assert.Null(_handler.Sent[0].Request.Headers.Authorization);
        using var doc = JsonDocument.Parse(_handler.Sent[0].Body);
        Assert.False(doc.RootElement.TryGetProperty("provider", out _));
    }

    [Fact]
    public async Task Returns_the_JSON_content_and_the_reported_token_counts()
    {
        _handler.Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.Equal("""{"ok":true}""", result.Json);
        Assert.Equal(120, result.InputTokens);
        Assert.Equal(7, result.OutputTokens);
    }

    [Fact]
    public async Task Estimates_tokens_when_the_provider_reports_none_and_strips_a_code_fence()
    {
        _handler.Then(HttpStatusCode.OK, Answer("```json\n{\"ok\":true}\n```", withUsage: false));

        var result = await Client().CompleteJsonAsync(Custom, AiSettingsService.TestRequest);

        Assert.True(result.Success);
        Assert.Equal("""{"ok":true}""", result.Json);
        Assert.True(result.InputTokens > 0);
        Assert.Equal(OpenAiCompatibleClient.EstimateTokens(11), result.OutputTokens);
    }

    [Fact]
    public async Task Waits_for_Retry_After_on_429_then_succeeds()
    {
        _handler
            .Then(HttpStatusCode.TooManyRequests, Error("slow down"), r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2)))
            .Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.True(result.Success);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, _delays);
        Assert.Equal(2, _handler.Sent.Count);
    }

    [Fact]
    public async Task Gives_up_after_three_429_retries_with_backoff()
    {
        for (var i = 0; i < 4; i++) _handler.Then(HttpStatusCode.TooManyRequests, Error("slow down"));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.False(result.Success);
        Assert.Equal(AiFailure.RateLimited, result.Failure);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) }, _delays);
        Assert.Equal(4, _handler.Sent.Count);
    }

    [Fact]
    public async Task Retries_a_server_error_once()
    {
        _handler.Then(HttpStatusCode.BadGateway, "").Then(HttpStatusCode.OK, Answer("""{"ok":true}"""));
        Assert.True((await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest)).Success);

        _handler.Then(HttpStatusCode.InternalServerError, "").Then(HttpStatusCode.ServiceUnavailable, "");
        var failed = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);
        Assert.Equal(AiFailure.ServerError, failed.Failure);
        Assert.Equal(4, _handler.Sent.Count);
    }

    [Fact]
    public async Task Times_out_after_one_retry()
    {
        _handler.ThenHang().ThenHang();

        var result = await Client(TimeSpan.FromMilliseconds(50)).CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.Equal(AiFailure.Timeout, result.Failure);
        Assert.Equal("Timed out.", result.Message);
        Assert.Equal(2, _handler.Sent.Count);
    }

    [Fact]
    public async Task Network_error_is_retried_once_then_reported()
    {
        _handler.ThenNetworkError().ThenNetworkError();

        var result = await Client().CompleteJsonAsync(Custom, AiSettingsService.TestRequest);

        Assert.Equal(AiFailure.Network, result.Failure);
        Assert.Equal(2, _handler.Sent.Count);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed()
    {
        _handler.ThenHang();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest, cts.Token));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "whatever", AiFailure.Auth, "Invalid API key.")]
    [InlineData(HttpStatusCode.Forbidden, "whatever", AiFailure.Auth, "The API key is not allowed to use this model.")]
    [InlineData(HttpStatusCode.NotFound, "The model `x` does not exist", AiFailure.ModelNotFound, "Model not found, or the server URL is wrong.")]
    [InlineData(HttpStatusCode.PaymentRequired, "Insufficient credits", AiFailure.Auth, "The AI account has no credit left.")]
    [InlineData(HttpStatusCode.BadRequest, "Invalid parameter: response_format of type json_schema is not supported", AiFailure.UnsupportedJson, "This model does not support JSON output.")]
    [InlineData(HttpStatusCode.NotFound, "No endpoints found that can handle the requested parameters.", AiFailure.UnsupportedJson, "This model does not support JSON output.")]
    [InlineData(HttpStatusCode.BadRequest, "max_tokens is too large", AiFailure.InvalidResponse, "max_tokens is too large")]
    public async Task Maps_provider_errors_to_one_short_message(HttpStatusCode status, string providerMessage, AiFailure failure, string message)
    {
        _handler.Then(status, Error(providerMessage));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.False(result.Success);
        Assert.Equal(failure, result.Failure);
        Assert.Equal(message, result.Message);
        Assert.Single(_handler.Sent);
    }

    [Fact]
    public async Task Provider_message_never_carries_the_key()
    {
        _handler.Then(HttpStatusCode.BadRequest, Error($"Bad key {Key} for this request"));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.DoesNotContain(Key, result.Message);
        Assert.Equal("Bad key *** for this request", result.Message);
    }

    [Fact]
    public async Task Non_JSON_answer_means_the_model_does_not_support_JSON_output()
    {
        _handler.Then(HttpStatusCode.OK, Answer("Sure! Here is your answer: ok"));

        var result = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.Equal(AiFailure.UnsupportedJson, result.Failure);
        Assert.Equal(120, result.InputTokens);
    }

    [Fact]
    public async Task Empty_or_garbled_answers_fail_cleanly()
    {
        _handler.Then(HttpStatusCode.OK, Answer("")).Then(HttpStatusCode.OK, "<html>oops</html>").Then(HttpStatusCode.OK, Error("upstream failed"));

        var empty = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);
        var html = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);
        var error = await Client().CompleteJsonAsync(OpenRouter, AiSettingsService.TestRequest);

        Assert.Equal("The model returned no answer.", empty.Message);
        Assert.Equal(AiFailure.InvalidResponse, html.Failure);
        Assert.Equal("upstream failed", error.Message);
    }

    [Fact]
    public async Task Azure_is_not_called_until_its_adapter_exists()
    {
        var azure = new AiConnection(AiProvider.AzureOpenAI, "https://contoso.openai.azure.com", "dep", "m", Key);

        var result = await Client().CompleteJsonAsync(azure, AiSettingsService.TestRequest);

        Assert.Equal(AiFailure.NotConfigured, result.Failure);
        Assert.Empty(_handler.Sent);
    }
}
