using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// OpenRouter chat-completions adapter (ADR-33). A typed HTTP client instead of the OpenAI SDK because the metering fields
/// (usage.cost, generation id, upstream provider) are only in the raw body. One POST per call, never retried here: a retry
/// would be a second billed generation. Request and response bodies and the API key are never logged.
/// </summary>
internal sealed class OpenRouterProvider : IAiProvider
{
    internal const string BaseUrl = AiProviderUrl.OpenRouterDefault;

    private readonly HttpClient http;
    private readonly Func<AiProviderConnection?> connection;
    private readonly Func<string, bool> supportsTemperature;

    /// <param name="supportsTemperature">True only when the catalog declares the temperature parameter for the model; unknown omits it.</param>
    public OpenRouterProvider(HttpClient http, string apiKey, Func<string, bool>? supportsTemperature = null)
        : this(http, () => new AiProviderConnection(BaseUrl, apiKey, 0), supportsTemperature)
    {
    }

    /// <param name="connection">Resolved at every call from the current settings (ADR-34); null = not configured.</param>
    internal OpenRouterProvider(HttpClient http, Func<AiProviderConnection?> connection, Func<string, bool>? supportsTemperature = null)
    {
        this.http = http;
        this.connection = connection;
        this.supportsTemperature = supportsTemperature ?? (_ => false);
    }

    public async Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        // Not configured (disabled, no key): an explicit failure before anything is built or sent, never a fallback.
        if (connection() is not { } current) return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable));
        // Version fence on the very connection used below: URL and key come from this snapshot only.
        if (request.SettingsVersion is { } pinned && pinned != current.Version)
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Detail: AiHarness.SettingsChangedDetail));
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, current.BaseUrl + "/chat/completions")
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(BuildBody(request).ToJsonString()))
            };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.ApiKey!);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return Parse(request.Pin.ServerModelId, (int)response.StatusCode, response.Headers.RetryAfter, body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout surfaces as a cancellation that the caller did not request.
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.Timeout, true));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, true));
        }
        catch (JsonException)
        {
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.MalformedOutput));
        }
    }

    internal JsonObject BuildBody(AiRequest request)
    {
        // Plain-text contracts (undefined schema) use the model's native prompt in the user turn, like the Sparky adapter.
        var plainText = request.Schema.ValueKind == JsonValueKind.Undefined;
        var parts = new JsonArray();
        if (plainText) parts.Add(new JsonObject { ["type"] = "text", ["text"] = request.Instructions });
        if (request.Input.Text.Length > 0) parts.Add(new JsonObject { ["type"] = "text", ["text"] = request.Input.Text });
        foreach (var image in request.Input.Images)
        {
            parts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject
                {
                    ["url"] = $"data:{image.MimeType};base64,{Convert.ToBase64String(image.Bytes.Span)}"
                }
            });
        }

        var messages = new JsonArray();
        if (!plainText) messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.Instructions });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = parts });

        var body = new JsonObject
        {
            ["model"] = request.Pin.ServerModelId,
            ["messages"] = messages,
            ["max_tokens"] = request.MaxOutputTokens
        };
        if (supportsTemperature(request.Pin.ServerModelId)) body["temperature"] = 0;
        if (!plainText)
        {
            body["response_format"] = request.Pin.StructuredOutput
                ? new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = request.Pin.Version.Replace('-', '_'),
                        ["strict"] = true,
                        ["schema"] = JsonNode.Parse(request.Schema.GetRawText())
                    }
                }
                : new JsonObject { ["type"] = "json_object" };
        }

        // Fixed policy (ADR-33): same-model endpoints only, zero data retention, no fallback to other endpoints or models.
        body["provider"] = new JsonObject
        {
            ["require_parameters"] = true,
            ["data_collection"] = "deny",
            ["zdr"] = true,
            ["sort"] = "price",
            ["allow_fallbacks"] = false
        };
        return body;
    }

    internal static AiProviderResult Parse(string requestedModel, int status, RetryConditionHeaderValue? retryAfter, byte[] body)
    {
        JsonDocument? document = null;
        try
        {
            try { document = JsonDocument.Parse(body); }
            catch (JsonException) { /* non-JSON error pages and truncated bodies carry no usage */ }
            var root = document?.RootElement ?? default;
            var objectRoot = root.ValueKind == JsonValueKind.Object;
            var (usage, inputTokens, outputTokens) = objectRoot ? ReadUsage(root) : (new AiUsageMetadata(), (long?)null, (long?)null);

            if (status is < 200 or >= 300)
            {
                return AiProviderResult.Failed(MapStatus(status, retryAfter), inputTokens, outputTokens, usage);
            }
            if (!objectRoot) return AiProviderResult.Failed(new AiFailure(AiFailureCode.MalformedOutput), null, null, usage);

            // A 200 can still carry a top-level error (the generation failed after the headers were sent).
            var hasChoices = root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0;
            if (!hasChoices)
            {
                var errorStatus = root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("code", out var code) && code.TryGetInt32(out var number) ? number : 502;
                return AiProviderResult.Failed(errorStatus is >= 400 and < 600 ? MapStatus(errorStatus, retryAfter)
                    : new AiFailure(AiFailureCode.MalformedOutput), inputTokens, outputTokens, usage);
            }

            // Canonical model mapping: OpenRouter reports the model id without the variant tag (":free", ":nitro", ...) that
            // selects a variant of the same weights, so "vendor/model:free" requested is "vendor/model" answered. Anything else
            // is a different model that was not authorized: the output is discarded, the cost is kept.
            if (!ModelMatches(requestedModel, usage.ActualModel))
            {
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable), inputTokens, outputTokens, usage);
            }

            var choice = choices[0];
            var finish = ReadString(choice, "finish_reason");
            var message = choice.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
            var hasToolCalls = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("tool_calls", out var calls) &&
                calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() > 0;
            if (finish == "length") return AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated), inputTokens, outputTokens, usage);
            if (hasToolCalls || finish == "tool_calls")
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.UnsupportedCapability), inputTokens, outputTokens, usage);
            if (finish == "error")
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.ProviderFailure), inputTokens, outputTokens, usage);
            if (finish != "stop")
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.UnsupportedCapability), inputTokens, outputTokens, usage);

            return new AiProviderResult(ReadContent(message), null, inputTokens, outputTokens, usage);
        }
        finally { document?.Dispose(); }
    }

    internal static bool ModelMatches(string requested, string? actual)
    {
        if (string.IsNullOrEmpty(actual)) return false;
        if (string.Equals(actual, requested, StringComparison.OrdinalIgnoreCase)) return true;
        var variant = requested.IndexOf(':', StringComparison.Ordinal);
        return variant > 0 && string.Equals(actual, requested[..variant], StringComparison.OrdinalIgnoreCase);
    }

    private static AiFailure MapStatus(int status, RetryConditionHeaderValue? retryAfter) => status switch
    {
        // 402: out of credits. Retrying cannot help and would only repeat the rejected spend.
        402 => new AiFailure(AiFailureCode.ProviderFailure),
        401 or 403 => new AiFailure(AiFailureCode.Unavailable),
        429 => new AiFailure(AiFailureCode.RateLimited, true, ReadRetryAfter(retryAfter)),
        408 or 504 => new AiFailure(AiFailureCode.Timeout, true, ReadRetryAfter(retryAfter)),
        413 => new AiFailure(AiFailureCode.ContextLimit),
        >= 500 => new AiFailure(AiFailureCode.Unavailable, true, ReadRetryAfter(retryAfter)),
        _ => new AiFailure(AiFailureCode.Unavailable)
    };

    private static TimeSpan? ReadRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null) return null;
        if (header.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (header.Date is { } date) return date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero;
        return null;
    }

    private static (AiUsageMetadata Usage, long? Input, long? Output) ReadUsage(JsonElement root)
    {
        var choice = root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0 && choices[0].ValueKind == JsonValueKind.Object ? choices[0] : default;
        var finish = choice.ValueKind == JsonValueKind.Object
            ? ReadString(choice, "finish_reason") ?? ReadString(choice, "native_finish_reason") : null;
        long? input = null, output = null, total = null, reasoning = null, cached = null, cacheWrite = null;
        decimal? cost = null;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            input = ReadLong(usage, "prompt_tokens");
            output = ReadLong(usage, "completion_tokens");
            total = ReadLong(usage, "total_tokens");
            cost = ReadDecimal(usage, "cost");
            if (usage.TryGetProperty("prompt_tokens_details", out var promptDetails) && promptDetails.ValueKind == JsonValueKind.Object)
            {
                cached = ReadLong(promptDetails, "cached_tokens");
                cacheWrite = ReadLong(promptDetails, "cache_write_tokens");
            }
            if (usage.TryGetProperty("completion_tokens_details", out var completionDetails) &&
                completionDetails.ValueKind == JsonValueKind.Object)
            {
                reasoning = ReadLong(completionDetails, "reasoning_tokens");
            }
        }
        return (new AiUsageMetadata(ReadString(root, "model"), ReadString(root, "provider"), ReadString(root, "id"), total,
            reasoning, cached, cacheWrite, cost, finish), input, output);
    }

    private static string ReadContent(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content)) return string.Empty;
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
        if (content.ValueKind != JsonValueKind.Array) return string.Empty;
        var text = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object && ReadString(part, "type") == "text" && ReadString(part, "text") is { } value)
                text.Append(value);
        }
        return text.ToString();
    }

    private static string? ReadString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static long? ReadLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number) return null;
        if (value.TryGetInt64(out var whole)) return whole >= 0 ? whole : null;
        return value.TryGetDouble(out var fraction) && fraction >= 0 && fraction < long.MaxValue ? (long)fraction : null;
    }

    /// <summary>An explicit 0 is a real zero cost; a missing, null or unparsable value is unknown.</summary>
    private static decimal? ReadDecimal(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number) return value.TryGetDecimal(out var number) && number >= 0 ? number : null;
        return value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed) && parsed >= 0 ? parsed : null;
    }
}
