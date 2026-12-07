using System.ClientModel;
using System.ClientModel.Primitives;
using System.Globalization;
using Microsoft.Extensions.AI;
using OpenAI;

namespace bBasket.Infrastructure.Ai;

public sealed class OpenAiCompatibleProvider(OpenAIClient client) : IAiProvider
{
    internal static OpenAiCompatibleProvider Create(Uri endpoint, string key, HttpClient transport)
        => new(new OpenAIClient(new ApiKeyCredential(key), new OpenAIClientOptions
        {
            Endpoint = endpoint,
            RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(transport),
            NetworkTimeout = AiHarness.ProviderTimeout + TimeSpan.FromSeconds(10)
        }));

    public async Task<IReadOnlySet<string>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var models = await client.GetOpenAIModelClient().GetModelsAsync(cancellationToken);
        return models.Value.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var chat = client.GetChatClient(request.Pin.ServerModelId).AsIChatClient();
            // Plain-text contracts use the model's native prompt in the user turn, as the model was trained for it.
            var plainText = request.Schema.ValueKind == System.Text.Json.JsonValueKind.Undefined;
            var structured = request.Pin.StructuredOutput && !plainText;
            var content = new List<AIContent>();
            if (plainText) content.Add(new TextContent(request.Instructions));
            if (request.Input.Text.Length > 0) content.Add(new TextContent(request.Input.Text));
            content.AddRange(request.Input.Images.Select(image => new DataContent(image.Bytes, image.MimeType)));
            var options = new ChatOptions
            {
                MaxOutputTokens = request.MaxOutputTokens,
                Temperature = 0,
                ResponseFormat = plainText ? ChatResponseFormat.Text : structured
                    ? ChatResponseFormat.ForJsonSchema(request.Schema, request.Pin.Version.Replace('-', '_'))
                    : ChatResponseFormat.Json,
                AdditionalProperties = structured ? new() { ["Strict"] = true } : null
            };
            ChatMessage[] messages = plainText ? [new(ChatRole.User, content)]
                : [new(ChatRole.System, request.Instructions), new(ChatRole.User, content)];
            var response = await chat.GetResponseAsync(messages, options, cancellationToken);
            if (!string.Equals(response.ModelId, request.Pin.ServerModelId, StringComparison.Ordinal))
            {
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable));
            }
            if (response.FinishReason == ChatFinishReason.Length)
            {
                // llama.cpp does not report reasoning tokens today; where a server does, thinking that ate the budget is named as such.
                var thinkingOnly = string.IsNullOrWhiteSpace(response.Text) && response.Usage?.ReasoningTokenCount is > 0;
                return AiProviderResult.Failed(new AiFailure(thinkingOnly ? AiFailureCode.ReasoningBudgetExhausted : AiFailureCode.Truncated));
            }
            if (response.FinishReason != ChatFinishReason.Stop || response.Messages.Any(message =>
                    message.Contents.OfType<FunctionCallContent>().Any()))
            {
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.UnsupportedCapability));
            }
            return new AiProviderResult(response.Text, null, response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount);
        }
        catch (ClientResultException exception)
        {
            return AiProviderResult.Failed(exception.Status switch
            {
                429 => new AiFailure(AiFailureCode.RateLimited, true, ReadRetryAfter(exception)),
                408 or 504 => new AiFailure(AiFailureCode.Timeout, true, ReadRetryAfter(exception)),
                413 => new AiFailure(AiFailureCode.ContextLimit),
                >= 500 or 0 => new AiFailure(AiFailureCode.Unavailable, true, ReadRetryAfter(exception)),
                _ => new AiFailure(AiFailureCode.Unavailable)
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, true));
        }
        catch (System.Text.Json.JsonException)
        {
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.MalformedOutput));
        }
    }

    private static TimeSpan? ReadRetryAfter(ClientResultException exception)
    {
        if (exception.GetRawResponse()?.Headers.TryGetValue("Retry-After", out var value) != true) return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            return TimeSpan.FromSeconds(seconds);
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            return date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero;
        return null;
    }
}

public sealed class FakeAiProvider : IAiProvider
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<AiSpecialist, Func<AiRequest, CancellationToken, Task<AiProviderResult>>> scripts = new();

    /// <summary>
    /// Scripts the answer of one specialist (synthetic provider for automated tests only; the harness still validates the
    /// raw text against the contract). Pass null to restore the built-in answer.
    /// </summary>
    public void Script(AiSpecialist specialist, Func<AiRequest, CancellationToken, Task<AiProviderResult>>? handler)
    {
        if (handler is null) scripts.TryRemove(specialist, out _);
        else scripts[specialist] = handler;
    }

    public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scripts.TryGetValue(request.Pin.Specialist, out var script)) return script(request, cancellationToken);
        var result = request.Pin.Specialist switch
        {
            // The fake reads nothing: one synthetic line and no economic claims, so the draft goes to manual review.
            AiSpecialist.ReceiptTranscriber => "image_index=0 text [0, 0, 1000, 40]\nSYNTHETIC FAKE OUTPUT",
            AiSpecialist.ReceiptExtractor => """{"facts":{"merchant":null,"legalName":null,"vatNumber":null,"address":null,"date":null,"time":null,"number":null,"currency":null,"total":null},"events":[]}""",
            AiSpecialist.NutritionExtractor => """{"bases":[],"coverage":{"pages":[],"incomplete":true},"warnings":["NoNutritionTable"],"weights":[]}""",
            _ => """{"decisions":[]}"""
        };
        return Task.FromResult(new AiProviderResult(result, null));
    }
}

/// <summary>
/// Asks Qwen-style chat templates to skip the reasoning phase. Hidden reasoning otherwise consumes the
/// output budget of whole-page vision extraction and ends the response as truncated.
/// </summary>
public sealed class DisableThinkingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.Content is { } content &&
            request.RequestUri?.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal) == true)
        {
            var body = System.Text.Json.Nodes.JsonNode.Parse(await content.ReadAsStringAsync(cancellationToken))!.AsObject();
            body["chat_template_kwargs"] = new System.Text.Json.Nodes.JsonObject { ["enable_thinking"] = false };
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
            content.Dispose();
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Removes the Authorization header that carries the "no key" placeholder, so a keyless llama.cpp gets no credential at all.</summary>
internal sealed class NoPlaceholderAuthHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization is { Parameter: AiDeployment.SparkyNoAuthPlaceholder }) request.Headers.Authorization = null;
        return base.SendAsync(request, cancellationToken);
    }
}

internal sealed class BoundedAiResponseHandler(HttpMessageHandler inner, long maxBytes = 1024 * 1024) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        try
        {
            await response.Content.LoadIntoBufferAsync(maxBytes, cancellationToken);
            return response;
        }
        catch { response.Dispose(); throw; }
    }
}
