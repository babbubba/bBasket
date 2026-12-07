using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// OpenRouter chat-completions adapter (ADR-33). A typed HTTP client instead of the OpenAI SDK because the metering fields
/// (usage.cost, generation id, upstream provider) are only in the raw body. One POST per call, never retried here: a retry
/// would be a second billed generation. Request and response bodies and the API key are never logged; of a refused call only
/// status, OpenRouter code, provider and the sanitized error message are (issue #2).
/// </summary>
internal sealed partial class OpenRouterProvider : IAiProvider
{
    internal const string BaseUrl = AiProviderUrl.OpenRouterDefault;

    private readonly HttpClient http;
    private readonly Func<AiProviderConnection?> connection;
    private readonly Func<string, bool> supportsTemperature;
    private readonly Func<string, bool?> supportsReasoning;
    private readonly Func<string, AiDataMode, CancellationToken, Task<bool>> endpointPreflight;
    private readonly ILogger logger;

    /// <param name="supportsTemperature">True only when the catalog declares the temperature parameter for the model; unknown omits it.</param>
    /// <param name="supportsReasoning">Catalog answer for the unified reasoning parameter: null = unknown (the pinned setting is still sent).</param>
    /// <param name="endpointPreflight">Protected-mode check before sending: false only on a definite no-ZDR-endpoint answer; nothing is sent then.</param>
    public OpenRouterProvider(HttpClient http, string apiKey, Func<string, bool>? supportsTemperature = null,
        Func<string, bool?>? supportsReasoning = null)
        : this(http, () => new AiProviderConnection(BaseUrl, apiKey, 0), supportsTemperature, null, supportsReasoning)
    {
    }

    /// <param name="connection">Resolved at every call from the current settings (ADR-34); null = not configured.</param>
    /// <param name="logger">Receives the sanitized reason of a refused call (issue #2); the message never enters the result.</param>
    internal OpenRouterProvider(HttpClient http, Func<AiProviderConnection?> connection, Func<string, bool>? supportsTemperature = null,
        ILogger? logger = null, Func<string, bool?>? supportsReasoning = null,
        Func<string, AiDataMode, CancellationToken, Task<bool>>? endpointPreflight = null)
    {
        this.http = http;
        this.connection = connection;
        this.supportsReasoning = supportsReasoning ?? (_ => null);
        this.endpointPreflight = endpointPreflight ?? ((_, _, _) => Task.FromResult(true));
        this.supportsTemperature = supportsTemperature ?? (_ => false);
        this.logger = logger ?? NullLogger.Instance;
    }

    public async Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        // Not configured (disabled, no key): an explicit failure before anything is built or sent, never a fallback.
        if (connection() is not { } current) return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable));
        // Version fence on the very connection used below: URL and key come from this snapshot only.
        if (request.SettingsVersion is { } pinned && pinned != current.Version)
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Detail: AiHarness.SettingsChangedDetail));
        // The data policy comes from the very connection snapshot the version fence above just checked, so the body can never carry a
        // policy other than the one the job was pinned with (ADR-35).
        var policy = AiDataModes.Name(current.DataMode);
        try
        {
            // Protected mode: refuse before sending only on a definite "no ZDR endpoint" answer from a fresh catalog and a fresh ZDR list
            // (nothing leaves the process, nothing falls back). Anything uncertain is sent: the body always carries zdr:true and
            // data_collection:deny, which OpenRouter enforces itself.
            if (!await endpointPreflight(request.Pin.ServerModelId, current.DataMode, cancellationToken))
            {
                logger.LogWarning("OpenRouter preflight refused {Specialist} call {CorrelationId} for model {Model}: no zero-data-retention endpoint is listed for it; nothing was sent.",
                    request.Pin.Specialist, request.CorrelationId, request.Pin.ServerModelId);
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.NoCompliantEndpoint, Detail: "preflight no_zdr_endpoint"));
            }
            using var message = new HttpRequestMessage(HttpMethod.Post, current.BaseUrl + "/chat/completions")
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(BuildBody(request, current.DataMode).ToJsonString()))
            };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.ApiKey!);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // Recorded before the send: a call that then times out or is cancelled still left with this policy (ADR-35).
            request.Trace?.Sent(current.DataMode);
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var result = Parse(request.Pin.ServerModelId, (int)response.StatusCode, response.Headers.RetryAfter, body);
            var upstream = result.Failure is null ? default : ReadError(body);
            if (result.Failure is { } failure && (upstream.Message is not null || upstream.Code is not null))
            {
                // Status, OpenRouter code, provider and sanitized message only: never prompt, images, raw upstream body or key.
                logger.LogWarning("OpenRouter refused {Specialist} call {CorrelationId} for model {Model}: {Failure}. {Reason}",
                    request.Pin.Specialist, request.CorrelationId, request.Pin.ServerModelId, failure.Code,
                    Describe((int)response.StatusCode, upstream, includeMessage: true));
            }
            return WithPolicy(result, policy);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout surfaces as a cancellation that the caller did not request.
            return WithPolicy(AiProviderResult.Failed(new AiFailure(AiFailureCode.Timeout, true)), policy);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return WithPolicy(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, true)), policy);
        }
        catch (JsonException)
        {
            return WithPolicy(AiProviderResult.Failed(new AiFailure(AiFailureCode.MalformedOutput)), policy);
        }
    }

    /// <summary>Stamps the policy that the request body carried on the result, so the usage ledger records what was really applied.</summary>
    private static AiProviderResult WithPolicy(AiProviderResult result, string policy)
        => result with { Usage = (result.Usage ?? new AiUsageMetadata()) with { DataPolicy = policy } };

    internal JsonObject BuildBody(AiRequest request, AiDataMode dataMode = AiDataMode.Protected)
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
        if (ReasoningBody(request.Pin) is { } reasoning) body["reasoning"] = reasoning;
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

        // Routing policy (ADR-33, ADR-35): same-model endpoints only, no fallback to other endpoints or models, required parameters
        // honoured. Data retention follows the configured mode: protected (default) = zero data retention and no data collection;
        // permissive (explicit admin choice) = endpoints that may retain or use the requests.
        body["provider"] = new JsonObject
        {
            ["require_parameters"] = true,
            ["data_collection"] = AiDataModes.DataCollection(dataMode),
            ["zdr"] = AiDataModes.Zdr(dataMode),
            ["sort"] = "price",
            ["allow_fallbacks"] = false
        };
        return body;
    }

    /// <summary>
    /// The unified <c>reasoning</c> object for the pinned setting (null = send no reasoning key). Off = <c>{"enabled":false}</c>, only when
    /// the model accepts the parameter (a model without reasoning gets nothing); Effort = <c>{"effort":e}</c>; Budget = <c>{"max_tokens":n}</c>.
    /// ModelDefault and legacy revisions (no setting) send nothing. <c>exclude</c> is never used: it hides reasoning, it does not turn it off.
    /// </summary>
    internal JsonObject? ReasoningBody(AiModelPin pin)
    {
        var setting = pin.Reasoning;
        if (setting is null) return null;
        switch (setting.Mode)
        {
            case AiReasoningMode.Off:
                return supportsReasoning(pin.ServerModelId) == false ? null : new JsonObject { ["enabled"] = false };
            case AiReasoningMode.Effort when !string.IsNullOrEmpty(setting.Effort):
                return new JsonObject { ["effort"] = setting.Effort };
            case AiReasoningMode.Budget when setting.MaxTokens is { } tokens:
                return new JsonObject { ["max_tokens"] = tokens };
            default:
                return null;
        }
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
                var upstream = objectRoot ? ReadError(root) : default;
                return AiProviderResult.Failed(MapError(status, retryAfter, upstream), inputTokens, outputTokens, usage);
            }
            if (!objectRoot) return AiProviderResult.Failed(new AiFailure(AiFailureCode.MalformedOutput), null, null, usage);

            // A 200 can still carry a top-level error (the generation failed after the headers were sent).
            var hasChoices = root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0;
            if (!hasChoices)
            {
                var upstream = ReadError(root);
                var errorStatus = upstream.Code ?? 502;
                return AiProviderResult.Failed(errorStatus is >= 400 and < 600 ? MapError(errorStatus, retryAfter, upstream, status)
                    : new AiFailure(AiFailureCode.MalformedOutput, Detail: Describe(status, upstream)), inputTokens, outputTokens, usage);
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
            if (finish == "length")
            {
                // The budget ran out. With no visible answer and reasoning tokens spent, the model was still thinking: say so.
                var thinkingOnly = string.IsNullOrWhiteSpace(ReadContent(message)) && usage.ReasoningTokens is > 0;
                return AiProviderResult.Failed(new AiFailure(thinkingOnly ? AiFailureCode.ReasoningBudgetExhausted : AiFailureCode.Truncated),
                    inputTokens, outputTokens, usage);
            }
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

    /// <summary>
    /// The error object of an OpenRouter answer: <c>error.code</c>, <c>error.message</c> and, from the metadata, only the provider
    /// name. <c>error.metadata.raw</c> is never read: it is the upstream body and may echo the request.
    /// </summary>
    internal readonly record struct UpstreamError(int? Code, string? Message, string? ProviderName);

    private static UpstreamError ReadError(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return ReadError(document.RootElement);
        }
        catch (JsonException) { return default; }
    }

    private static UpstreamError ReadError(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
            return default;
        int? code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var number)
            ? number : null;
        var provider = error.TryGetProperty("metadata", out var metadata) ? ReadString(metadata, "provider_name") : null;
        return new UpstreamError(code, ReadString(error, "message"), provider);
    }

    /// <summary>
    /// OpenRouter answers 404 "No endpoints found ..." (data policy, required parameters) or "No allowed providers ..." when the
    /// configured policy (by default ZDR and data_collection deny; always require_parameters, no fallback) leaves no endpoint for the
    /// model, e.g. a ":free" variant served only by an endpoint that retains data while the protected mode is active. A plain unknown model is a different 404 and stays Unavailable.
    /// </summary>
    internal static bool IsNoCompliantEndpoint(int status, UpstreamError upstream)
        => (status == 404 || upstream.Code == 404) && upstream.Message is { } message && NoEndpointPattern().IsMatch(message);

    /// <param name="httpStatus">The HTTP status of the answer when it differs from the error code (an error carried by a 200).</param>
    private static AiFailure MapError(int status, RetryConditionHeaderValue? retryAfter, UpstreamError upstream, int? httpStatus = null)
    {
        var detail = Describe(httpStatus ?? status, upstream);
        if (IsNoCompliantEndpoint(status, upstream)) return new AiFailure(AiFailureCode.NoCompliantEndpoint, Detail: detail);
        return MapStatus(status, retryAfter) with { Detail = detail };
    }

    /// <summary>
    /// Reason of a failed call: HTTP status, OpenRouter code and provider; with <paramref name="includeMessage"/> (log only) also the
    /// error message, sanitized (one line, control characters removed, anything shaped like an API key redacted, at most 200
    /// characters). The message never enters <see cref="AiFailure.Detail"/>. Never prompt, images, raw upstream body or key.
    /// </summary>
    internal static string Describe(int status, UpstreamError upstream, bool includeMessage = false)
    {
        var text = new StringBuilder("openrouter http=").Append(status.ToString(CultureInfo.InvariantCulture));
        if (upstream.Code is { } code) text.Append(" code=").Append(code.ToString(CultureInfo.InvariantCulture));
        if (Sanitize(upstream.ProviderName, 64) is { } provider) text.Append(" provider=").Append(provider);
        if (includeMessage && Sanitize(upstream.Message, 200) is { } message) text.Append(" message=\"").Append(message).Append('"');
        return text.ToString();
    }

    internal static string? Sanitize(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var flat = Whitespace().Replace(new string(value.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()), " ").Trim();
        flat = KeyPattern().Replace(flat, "[redacted]").Replace('"', '\'');
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    [GeneratedRegex(@"\bno (endpoints|allowed providers)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoEndpointPattern();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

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
