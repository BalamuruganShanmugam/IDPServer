using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Ai;
using BoldIdp.Domain.Ai;

namespace BoldIdp.Infrastructure.Ai;

/// <summary>
/// <see cref="IAiClient"/> for every provider that accepts the OpenAI chat-completions request: OpenRouter, OpenAI, Google Gemini
/// (its OpenAI-compatible endpoint), Custom servers (vLLM, Ollama and similar) and Azure OpenAI, whose URL, key header and
/// some error wording come from <see cref="AzureOpenAiAdapter"/>.
/// <list type="bullet">
/// <item>Sends <c>temperature = 0</c> and the JSON schema in strict mode.</item>
/// <item>On OpenRouter, always asks for zero-data-retention endpoints, denies providers that collect data, and only routes to
/// endpoints that support every parameter sent (so a model without JSON-schema support fails instead of ignoring it).</item>
/// <item>30-second timeout per attempt. 429: waits for Retry-After (or 1 s, 2 s, 4 s), up to 3 retries. 5xx, timeout or network
/// error: one retry.</item>
/// <item>Never logs or returns the request, the response body, the document text or the key.</item>
/// </list>
/// </summary>
public sealed class OpenAiCompatibleClient : IAiClient
{
    public const string HttpClientName = "ai";
    public const int MaxRateLimitRetries = 3;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);
    private const int MaxMessageLength = 200;

    private readonly IHttpClientFactory _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeSpan _timeout;

    public OpenAiCompatibleClient(IHttpClientFactory http)
        : this(http, null, null)
    {
    }

    /// <param name="delay">Waits between retries; tests pass one that returns at once.</param>
    /// <param name="timeout">Per-attempt timeout; defaults to <see cref="DefaultTimeout"/>.</param>
    public OpenAiCompatibleClient(IHttpClientFactory http, Func<TimeSpan, CancellationToken, Task>? delay, TimeSpan? timeout)
    {
        _http = http;
        _delay = delay ?? Task.Delay;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<AiCompletionResult> CompleteJsonAsync(AiConnection connection, AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        var azure = connection.Provider == AiProvider.AzureOpenAI;
        Uri? url;
        if (azure)
        {
            if (connection.DeploymentName.Trim().Length == 0)
            {
                return AiCompletionResult.Fail(AiFailure.NotConfigured, AiSettingsMessages.EnterDeployment);
            }

            url = AzureOpenAiAdapter.ChatUrl(connection.BaseUrl, connection.DeploymentName);
        }
        else
        {
            Uri.TryCreate(connection.BaseUrl.TrimEnd('/') + "/chat/completions", UriKind.Absolute, out url);
        }

        if (url is null)
        {
            return AiCompletionResult.Fail(AiFailure.NotConfigured, AiSettingsMessages.InvalidServerUrl);
        }

        var body = BuildBody(connection, request);
        var client = _http.CreateClient(HttpClientName);
        var rateLimitRetries = 0;
        var otherRetries = 0;
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_timeout);
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (azure)
            {
                AzureOpenAiAdapter.Authorize(message, connection.ApiKey);
            }
            else if (connection.ApiKey.Length > 0)
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.ApiKey);
            }

            if (connection.Provider == AiProvider.OpenRouter)
            {
                message.Headers.TryAddWithoutValidation("X-Title", "Bold IDP");
            }

            HttpStatusCode status;
            string text;
            TimeSpan? retryAfter;
            try
            {
                using var response = await client.SendAsync(message, timeout.Token);
                status = response.StatusCode;
                retryAfter = RetryAfter(response);
                text = await response.Content.ReadAsStringAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (otherRetries++ < 1) continue;
                return AiCompletionResult.Fail(AiFailure.Timeout, "Timed out.");
            }
            catch (HttpRequestException)
            {
                if (otherRetries++ < 1) continue;
                return AiCompletionResult.Fail(AiFailure.Network, "Could not reach the AI service. Check the server URL.");
            }

            var code = (int)status;
            if (code is >= 200 and < 300)
            {
                return Parse(text, request);
            }

            if (status == HttpStatusCode.TooManyRequests)
            {
                if (rateLimitRetries < MaxRateLimitRetries)
                {
                    await _delay(retryAfter ?? TimeSpan.FromSeconds(1 << rateLimitRetries), cancellationToken);
                    rateLimitRetries++;
                    continue;
                }

                return AiCompletionResult.Fail(AiFailure.RateLimited, "Too many requests. Try again later.");
            }

            if (code >= 500)
            {
                if (otherRetries++ < 1) continue;
                return AiCompletionResult.Fail(AiFailure.ServerError, "The AI service is not available right now.");
            }

            var providerMessage = ProviderMessage(text, connection.ApiKey);
            var azureMessage = azure ? AzureOpenAiAdapter.ErrorMessage(status, providerMessage) : null;
            if (azureMessage is not null)
            {
                var failure = status == HttpStatusCode.NotFound ? AiFailure.ModelNotFound : AiFailure.InvalidResponse;
                return AiCompletionResult.Fail(failure, azureMessage);
            }

            return ClientError(status, providerMessage);
        }
    }

    /// <summary>The JSON body. The schema is inserted as JSON, not as a string.</summary>
    public static string BuildBody(AiConnection connection, AiJsonRequest request)
    {
        using var schema = JsonDocument.Parse(request.JsonSchema);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("model", connection.Provider == AiProvider.AzureOpenAI ? AzureOpenAiAdapter.ModelFor(connection) : connection.Model);
            w.WriteNumber("temperature", 0);
            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "system");
            w.WriteString("content", request.Instructions);
            w.WriteEndObject();
            w.WriteStartObject();
            w.WriteString("role", "user");
            w.WriteString("content", request.Input);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("response_format");
            w.WriteString("type", "json_schema");
            w.WriteStartObject("json_schema");
            w.WriteString("name", request.SchemaName);
            w.WriteBoolean("strict", true);
            w.WritePropertyName("schema");
            schema.RootElement.WriteTo(w);
            w.WriteEndObject();
            w.WriteEndObject();
            if (connection.Provider == AiProvider.OpenRouter)
            {
                w.WriteStartObject("provider");
                w.WriteBoolean("zdr", true);
                w.WriteString("data_collection", "deny");
                w.WriteBoolean("require_parameters", true);
                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static AiCompletionResult Parse(string text, AiJsonRequest request)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return AiCompletionResult.Fail(AiFailure.InvalidResponse, "The AI service returned an unexpected answer.");
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                return AiCompletionResult.Fail(AiFailure.InvalidResponse, Shorten(ErrorText(error)) ?? "The AI service returned an error.");
            }

            var (inputTokens, outputTokens) = Usage(root);
            string? content = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
                && message.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String)
            {
                content = StripFence(contentElement.GetString()!);
            }

            if (string.IsNullOrWhiteSpace(content) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String
                && finish.GetString() == "content_filter")
            {
                return AiCompletionResult.Fail(AiFailure.InvalidResponse, "The provider's content filter blocked the answer.", inputTokens ?? 0, outputTokens ?? 0);
            }

            if (string.IsNullOrWhiteSpace(content))
            {
                return AiCompletionResult.Fail(AiFailure.InvalidResponse, "The model returned no answer.", inputTokens ?? 0, outputTokens ?? 0);
            }

            try
            {
                using var parsed = JsonDocument.Parse(content);
            }
            catch (JsonException)
            {
                return AiCompletionResult.Fail(AiFailure.UnsupportedJson, "This model does not support JSON output.", inputTokens ?? 0, outputTokens ?? 0);
            }

            return AiCompletionResult.Ok(
                content,
                inputTokens ?? EstimateTokens(request.Instructions.Length + request.Input.Length + request.JsonSchema.Length),
                outputTokens ?? EstimateTokens(content.Length));
        }
        catch (JsonException)
        {
            return AiCompletionResult.Fail(AiFailure.InvalidResponse, "The AI service returned an unexpected answer.");
        }
    }

    /// <summary>Most a dropdown shows; OpenRouter alone lists several hundred.</summary>
    public const int MaxModels = 1000;

    // Model ids that are not chat models (embeddings, speech, images, moderation, legacy completions).
    private static readonly string[] NotChat =
        ["embed", "whisper", "tts", "dall-e", "moderation", "davinci", "babbage", "imagen", "image", "transcribe", "audio", "aqa", "veo"];

    /// <summary>
    /// GET <c>{base}/models</c>, OpenAI shape <c>{ data: [ { id, name? } ] }</c>. OpenRouter is asked only for models that support
    /// structured outputs, which extraction needs. Gemini's <c>models/</c> prefix is removed. Non-chat models are left out; sorted by id.
    /// </summary>
    public async Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.Provider == AiProvider.AzureOpenAI)
        {
            return AiModelListResult.Fail("Azure uses your deployment name. Type it in Deployment; the model name is optional.");
        }

        var query = connection.Provider == AiProvider.OpenRouter ? "?supported_parameters=structured_outputs" : string.Empty;
        if (!Uri.TryCreate(connection.BaseUrl.TrimEnd('/') + "/models" + query, UriKind.Absolute, out var url))
        {
            return AiModelListResult.Fail(AiSettingsMessages.InvalidServerUrl);
        }

        var client = _http.CreateClient(HttpClientName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        if (connection.ApiKey.Length > 0)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.ApiKey);
        }

        HttpStatusCode status;
        string text;
        try
        {
            using var response = await client.SendAsync(message, timeout.Token);
            status = response.StatusCode;
            text = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AiModelListResult.Fail("Timed out.");
        }
        catch (HttpRequestException)
        {
            return AiModelListResult.Fail("Could not reach the AI service. Check the server URL.");
        }

        if ((int)status is < 200 or >= 300)
        {
            return status == HttpStatusCode.NotFound
                ? AiModelListResult.Fail("This server cannot list its models. Type the model name.")
                : AiModelListResult.Fail(ClientError(status, ProviderMessage(text, connection.ApiKey)).Message);
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return AiModelListResult.Fail("The model list could not be read. Type the model name.");
            }

            var models = new Dictionary<string, AiModelOption>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String) continue;
                var id = idElement.GetString()!.Trim();
                if (id.StartsWith("models/", StringComparison.Ordinal)) id = id["models/".Length..];
                if (id.Length == 0 || id.Length > TenantAiSettings.MaxModelLength || id.Any(char.IsWhiteSpace)) continue;
                var lower = id.ToLowerInvariant();
                if (NotChat.Any(lower.Contains)) continue;
                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString())
                    ? n.GetString()!.Trim()
                    : id;
                models.TryAdd(id, new AiModelOption(id, name));
            }

            return AiModelListResult.Ok(models.Values.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Take(MaxModels).ToList());
        }
        catch (JsonException)
        {
            return AiModelListResult.Fail("The model list could not be read. Type the model name.");
        }
    }

    private static AiCompletionResult ClientError(HttpStatusCode status, string? providerMessage)
    {
        var lower = providerMessage?.ToLowerInvariant() ?? string.Empty;
        var aboutJson = lower.Contains("response_format") || lower.Contains("json_schema") || lower.Contains("structured output")
            || (lower.Contains("no endpoints found") && (lower.Contains("support") || lower.Contains("parameter")));
        if (aboutJson)
        {
            return AiCompletionResult.Fail(AiFailure.UnsupportedJson, "This model does not support JSON output.");
        }

        return status switch
        {
            HttpStatusCode.Unauthorized => AiCompletionResult.Fail(AiFailure.Auth, "Invalid API key."),
            HttpStatusCode.Forbidden => AiCompletionResult.Fail(AiFailure.Auth, "The API key is not allowed to use this model."),
            HttpStatusCode.NotFound => AiCompletionResult.Fail(AiFailure.ModelNotFound, "Model not found, or the server URL is wrong."),
            HttpStatusCode.PaymentRequired => AiCompletionResult.Fail(AiFailure.Auth, "The AI account has no credit left."),
            _ => AiCompletionResult.Fail(AiFailure.InvalidResponse, providerMessage ?? "The AI service rejected the request."),
        };
    }

    /// <summary>The provider's error text (OpenAI shape <c>{"error":{"message":...}}</c>), shortened, with the key removed.</summary>
    private static string? ProviderMessage(string body, string apiKey)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error)
                ? ErrorText(error)
                : null;
            if (text is not null && apiKey.Length > 0)
            {
                text = text.Replace(apiKey, "***", StringComparison.Ordinal);
            }

            return Shorten(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ErrorText(JsonElement error) => error.ValueKind switch
    {
        JsonValueKind.String => error.GetString(),
        JsonValueKind.Object when error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString(),
        _ => null,
    };

    private static string? Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= MaxMessageLength ? line : line[..(MaxMessageLength - 1)] + "…";
    }

    private static (int? Input, int? Output) Usage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return (null, null);
        return (Int(usage, "prompt_tokens"), Int(usage, "completion_tokens"));

        static int? Int(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 0 ? n : null;
    }

    /// <summary>Some self-hosted models wrap JSON in a ``` fence even in JSON mode.</summary>
    private static string StripFence(string content)
    {
        var text = content.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        var firstLineEnd = text.IndexOf('\n');
        var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
        return firstLineEnd > 0 && lastFence > firstLineEnd ? text[(firstLineEnd + 1)..lastFence].Trim() : text;
    }

    /// <summary>About four characters per token, when the provider reports no usage.</summary>
    public static int EstimateTokens(int characters) => characters <= 0 ? 0 : (characters + 3) / 4;

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (wait is null || wait < TimeSpan.Zero) return null;
        return wait > MaxRetryAfter ? MaxRetryAfter : wait;
    }
}
