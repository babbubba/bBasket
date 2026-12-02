using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Synthetic OpenRouter fixtures: every test uses a stub handler, nothing reaches the network.</summary>
public sealed class OpenRouterTests
{
    internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(Uri? Uri, HttpMethod Method, string? Authorization, string Body)> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri, request.Method, request.Headers.Authorization?.ToString(), body));
            return Respond(request);
        }
    }

    internal sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan span) => now += span;
    }

    internal static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal const string CatalogJson = """
        {"data":[
         {"id":"acme/text-model:free","name":"Text Free","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":["temperature","structured_outputs","response_format"],"context_length":32000,
          "top_provider":{"max_completion_tokens":4096},"pricing":{"prompt":"0","completion":"0","request":"0"}},
         {"id":"acme/vision-model","name":"Vision","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},
          "supported_parameters":["response_format"],"context_length":128000,
          "pricing":{"prompt":"0.000001","completion":"0.000002","image":"0.0005","input_cache_read":"0.0000001"}},
         {"id":"acme/odd-price","name":"Odd","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":[],"context_length":16000,"pricing":{"prompt":"abc","completion":null}},
         {"id":"acme/tiny","name":"Tiny","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":[],"context_length":2048,"pricing":{"prompt":"0.1","completion":"0.1"}},
         {"id":"acme/image-gen","name":"Painter","architecture":{"input_modalities":["text"],"output_modalities":["image"]},"pricing":{}},
         {"id":"openrouter/auto","name":"Auto","architecture":{"input_modalities":["text"],"output_modalities":["text"]},"pricing":{"prompt":"-1","completion":"-1"}},
         {"id":"plainid","name":"No vendor","architecture":{"input_modalities":["text"],"output_modalities":["text"]},"pricing":{}},
         {"id":"acme/bad id","name":"Bad","architecture":{"input_modalities":["text"],"output_modalities":["text"]},"pricing":{}}
        ]}
        """;

    private static AiRequest Request(AiSpecialist specialist, string model, bool structured = true, bool plain = false,
        params AiImage[] images)
    {
        var schema = plain ? default : JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        var pin = new AiModelPin(specialist, AiProviderKind.OpenRouter, model, model, structured, AiContracts.VersionFor(specialist));
        return new AiRequest(pin, Guid.NewGuid(), "INSTRUCTIONS", schema, new AiInput("hello", images), 1234);
    }

    private static OpenRouterProvider Provider(StubHandler handler, Func<string, bool>? temperature = null)
        => new(new HttpClient(handler), "test-key-not-real", temperature);

    private const string Success = """
        {"id":"gen-123","model":"acme/text-model","provider":"UpstreamCo","choices":[{"finish_reason":"stop","native_finish_reason":"STOP",
         "message":{"role":"assistant","content":"{\"decisions\":[]}"}}],
         "usage":{"prompt_tokens":100,"completion_tokens":20,"total_tokens":120,"cost":0.00042,
          "prompt_tokens_details":{"cached_tokens":10,"cache_write_tokens":5},"completion_tokens_details":{"reasoning_tokens":7}}}
        """;

    [Fact]
    public async Task Success_reads_text_usage_cost_and_generation_metadata()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, Success));
        var result = await Provider(handler).InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);

        Assert.Null(result.Failure);
        Assert.Equal("""{"decisions":[]}""", result.Text);
        Assert.Equal((100L, 20L), (result.InputTokens, result.OutputTokens));
        var usage = result.Usage!;
        Assert.Equal(("gen-123", "acme/text-model", "UpstreamCo", "stop"),
            (usage.ExternalGenerationId, usage.ActualModel, usage.UpstreamProvider, usage.FinishReason));
        Assert.Equal(0.00042m, usage.CostUsd);
        Assert.Equal((120L, 7L, 10L, 5L), (usage.TotalTokens, usage.ReasoningTokens, usage.CachedTokens, usage.CacheWriteTokens));
        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", sent.Uri!.AbsoluteUri);
        Assert.Equal("Bearer test-key-not-real", sent.Authorization);
    }

    [Fact]
    public async Task Request_carries_fixed_privacy_policy_strict_schema_and_no_images_or_identifiers_for_text_specialists()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, Success));
        await Provider(handler, _ => true).InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var root = body.RootElement;
        Assert.Equal("acme/text-model", root.GetProperty("model").GetString());
        Assert.Equal(1234, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0, root.GetProperty("temperature").GetInt32());
        var policy = root.GetProperty("provider");
        Assert.True(policy.GetProperty("require_parameters").GetBoolean());
        Assert.Equal("deny", policy.GetProperty("data_collection").GetString());
        Assert.True(policy.GetProperty("zdr").GetBoolean());
        Assert.Equal("price", policy.GetProperty("sort").GetString());
        Assert.False(policy.GetProperty("allow_fallbacks").GetBoolean());
        Assert.False(root.TryGetProperty("models", out _));
        Assert.False(root.TryGetProperty("user", out _));
        var format = root.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.DoesNotContain("image_url", root.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_object_without_structured_flag_and_temperature_omitted_when_unknown()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, Success));
        await Provider(handler).InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model", structured: false), default);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.Equal("json_object", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.False(body.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task Plain_text_contract_puts_instructions_in_the_user_turn_and_sends_images_as_data_urls()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, Success));
        var image = new AiImage(new byte[] { 1, 2, 3 }, "image/png");
        await Provider(handler).InvokeAsync(Request(AiSpecialist.ReceiptTranscriber, "acme/vision-model", false, true, image), default);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var root = body.RootElement;
        Assert.False(root.TryGetProperty("response_format", out _));
        var messages = root.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        var parts = messages[0].GetProperty("content");
        Assert.Equal("INSTRUCTIONS", parts[0].GetProperty("text").GetString());
        Assert.Equal("data:image/png;base64,AQID", parts[2].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task Explicit_zero_cost_is_kept_and_missing_cost_is_unknown()
    {
        var zero = Success.Replace("\"cost\":0.00042", "\"cost\":0");
        var missing = Success.Replace("\"cost\":0.00042,", string.Empty, StringComparison.Ordinal);
        var free = await Provider(new StubHandler(_ => Json(HttpStatusCode.OK, zero)))
            .InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);
        var unknown = await Provider(new StubHandler(_ => Json(HttpStatusCode.OK, missing)))
            .InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);

        Assert.Equal(0m, free.Usage!.CostUsd);
        Assert.Null(unknown.Usage!.CostUsd);
        Assert.Equal("gen-123", unknown.Usage.ExternalGenerationId);
    }

    [Fact]
    public async Task Rejected_answers_keep_the_usage_that_was_billed()
    {
        var truncated = Success.Replace("\"finish_reason\":\"stop\"", "\"finish_reason\":\"length\"");
        var tools = Success.Replace("\"role\":\"assistant\"", "\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"c\"}]");
        var other = Success.Replace("\"model\":\"acme/text-model\"", "\"model\":\"acme/other-model\"");
        var cases = new[] { (truncated, AiFailureCode.Truncated), (tools, AiFailureCode.UnsupportedCapability),
            (other, AiFailureCode.Unavailable) };
        foreach (var (json, code) in cases)
        {
            var result = await Provider(new StubHandler(_ => Json(HttpStatusCode.OK, json)))
                .InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);
            Assert.Equal(code, result.Failure?.Code);
            Assert.Null(result.Text);
            Assert.Equal(0.00042m, result.Usage?.CostUsd);
            Assert.Equal("gen-123", result.Usage?.ExternalGenerationId);
            Assert.Equal((100L, 20L), (result.InputTokens, result.OutputTokens));
        }
    }

    [Theory]
    [InlineData("acme/text-model:free", "acme/text-model", true)]
    [InlineData("acme/text-model:free", "acme/text-model:free", true)]
    [InlineData("acme/text-model", "acme/text-model", true)]
    [InlineData("acme/text-model", "acme/text-model:free", false)]
    [InlineData("acme/text-model", "acme/other", false)]
    [InlineData("acme/text-model", null, false)]
    public void Model_mapping_accepts_only_the_requested_model_or_its_untagged_name(string requested, string? actual, bool accepted)
        => Assert.Equal(accepted, OpenRouterProvider.ModelMatches(requested, actual));

    [Theory]
    [InlineData(402, AiFailureCode.ProviderFailure, false)]
    [InlineData(401, AiFailureCode.Unavailable, false)]
    [InlineData(403, AiFailureCode.Unavailable, false)]
    [InlineData(429, AiFailureCode.RateLimited, true)]
    [InlineData(408, AiFailureCode.Timeout, true)]
    [InlineData(504, AiFailureCode.Timeout, true)]
    [InlineData(503, AiFailureCode.Unavailable, true)]
    [InlineData(413, AiFailureCode.ContextLimit, false)]
    public async Task Http_errors_map_to_failures_without_retrying_and_keep_usage_from_the_error_body(int status, AiFailureCode code,
        bool transient)
    {
        var handler = new StubHandler(_ =>
        {
            var response = Json((HttpStatusCode)status, """{"error":{"code":1,"message":"secret detail"},"usage":{"prompt_tokens":9,"cost":0.5}}""");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        var result = await Provider(handler).InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);

        Assert.Equal(code, result.Failure?.Code);
        Assert.Equal(transient, result.Failure?.Transient);
        Assert.Equal(status is 429 or 408 or 504 or 503 ? TimeSpan.FromSeconds(7) : null, result.Failure?.RetryAfter);
        Assert.DoesNotContain("secret detail", result.Failure?.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0.5m, result.Usage?.CostUsd);
        Assert.Equal(9L, result.InputTokens);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Non_json_error_body_still_returns_empty_usage_and_a_failure()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") });
        var result = await Provider(handler).InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);

        Assert.Equal(AiFailureCode.Unavailable, result.Failure?.Code);
        Assert.NotNull(result.Usage);
        Assert.Null(result.Usage.CostUsd);
    }

    [Fact]
    public void Catalog_keeps_only_activatable_text_models_and_parses_prices_without_inventing_zero()
    {
        var models = OpenRouterCatalog.Parse(Encoding.UTF8.GetBytes(CatalogJson)).ToDictionary(model => model.Id);

        Assert.Equal(["acme/odd-price", "acme/text-model:free", "acme/tiny", "acme/vision-model"], models.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(0m, models["acme/text-model:free"].Pricing.Prompt);
        Assert.Equal(0m, models["acme/text-model:free"].Pricing.Request);
        Assert.Null(models["acme/odd-price"].Pricing.Prompt);
        Assert.Null(models["acme/odd-price"].Pricing.Completion);
        Assert.Equal(0.0005m, models["acme/vision-model"].Pricing.Image);
        Assert.Equal(4096, models["acme/text-model:free"].MaxCompletionTokens);
        Assert.Equal(["text", "image"], models["acme/vision-model"].InputModalities);
    }

    [Fact]
    public void Compatibility_is_declared_never_verified_and_the_transcriber_stays_unverified()
    {
        var models = OpenRouterCatalog.Parse(Encoding.UTF8.GetBytes(CatalogJson)).ToDictionary(model => model.Id);
        var now = DateTimeOffset.UtcNow;
        AiSpecialistCompatibility Check(string id, AiSpecialist specialist) => OpenRouterCompatibility.Evaluate(models[id], specialist, now);

        Assert.Equal((AiCompatibilityStatus.Declared, "structured_outputs"), (Check("acme/text-model:free", AiSpecialist.ProductResolver).Status,
            Check("acme/text-model:free", AiSpecialist.ProductResolver).Reason));
        Assert.Equal("json_object", Check("acme/vision-model", AiSpecialist.ReceiptExtractor).Reason);
        Assert.Equal("plain_text_json", Check("acme/odd-price", AiSpecialist.MerchandiseClassifier).Reason);
        Assert.Equal("image_input_missing", Check("acme/text-model:free", AiSpecialist.NutritionExtractor).Reason);
        Assert.Equal(AiCompatibilityStatus.Incompatible, Check("acme/text-model:free", AiSpecialist.ReceiptTranscriber).Status);
        Assert.Equal((AiCompatibilityStatus.Declared, "transcriber_contract_unverified"),
            (Check("acme/vision-model", AiSpecialist.ReceiptTranscriber).Status, Check("acme/vision-model", AiSpecialist.ReceiptTranscriber).Reason));
        Assert.Equal("context_too_small", Check("acme/tiny", AiSpecialist.ProductResolver).Reason);
        Assert.All(models.Values.SelectMany(model => Enum.GetValues<AiSpecialist>().Select(specialist => Check(model.Id, specialist))),
            row => Assert.NotEqual(AiCompatibilityStatus.Verified, row.Status));
    }

    [Fact]
    public async Task Catalog_caches_serves_stale_on_error_and_rate_limits_manual_refresh()
    {
        var clock = new ManualClock();
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, CatalogJson));
        var catalog = new OpenRouterCatalog(new HttpClient(handler), "test-key-not-real", clock);

        var first = await catalog.GetAsync(default);
        Assert.False(first.Stale);
        await catalog.GetAsync(default);
        Assert.Single(handler.Requests);
        Assert.Equal("Bearer test-key-not-real", handler.Requests[0].Authorization);

        var throttled = await catalog.RefreshAsync(default);
        Assert.True(throttled.Throttled);
        Assert.Single(handler.Requests);

        clock.Advance(OpenRouterCatalog.Ttl + TimeSpan.FromSeconds(1));
        handler.Respond = _ => Json(HttpStatusCode.TooManyRequests, "{}");
        var stale = await catalog.GetAsync(default);
        Assert.True(stale.Stale);
        Assert.Equal(first.FetchedAt, stale.FetchedAt);
        Assert.Equal("catalog_rate_limited", stale.ErrorCode);
        Assert.Equal(first.Models.Count, stale.Models.Count);
        var requests = handler.Requests.Count;
        await catalog.GetAsync(default);
        Assert.Equal(requests, handler.Requests.Count);

        clock.Advance(OpenRouterCatalog.MinRefreshInterval + TimeSpan.FromSeconds(1));
        handler.Respond = _ => Json(HttpStatusCode.OK, CatalogJson);
        var refreshed = await catalog.RefreshAsync(default);
        Assert.False(refreshed.Throttled);
        Assert.False(refreshed.Snapshot!.Stale);
    }

    [Fact]
    public async Task Catalog_without_cache_reports_unavailable()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Unauthorized, "{}"));
        var catalog = new OpenRouterCatalog(new HttpClient(handler), "test-key-not-real", new ManualClock());

        var failure = await Assert.ThrowsAsync<OpenRouterCatalogException>(() => catalog.GetAsync(default));
        Assert.Equal("catalog_unauthorized", failure.Code);
        Assert.Null(catalog.Current);
    }

    internal static AiDeployment Deployment(params (string Key, string? Value)[] values)
        => new(new ConfigurationBuilder().AddInMemoryCollection(values.Select(item => new KeyValuePair<string, string?>(item.Key, item.Value))).Build());

    [Fact]
    public void Deployment_keeps_fake_and_sparky_unchanged_and_openrouter_is_independent_and_opt_in()
    {
        var fake = Deployment();
        Assert.Equal(AiProviderKind.Fake, fake.DefaultKind);
        Assert.True(fake.IsAvailable(AiProviderKind.Fake));
        Assert.False(fake.IsAvailable(AiProviderKind.OpenRouter));
        // ADR-34: enabled without a key is not a startup error; the provider is simply not configured (no fallback).
        Assert.False(Deployment(("Ai:OpenRouter:Enabled", "true")).IsAvailable(AiProviderKind.OpenRouter));
        Assert.False(Deployment(("Ai:Mode", "OpenRouter")).IsAvailable(AiProviderKind.OpenRouter));
        Assert.Throws<InvalidOperationException>(() => Deployment(("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "bad key")));

        var cloud = Deployment(("Ai:Mode", "OpenRouter"), ("Ai:OpenRouter:ApiKey", "k-not-real"));
        Assert.True(cloud.IsAvailable(AiProviderKind.OpenRouter));
        Assert.False(cloud.IsAvailable(AiProviderKind.Sparky));
        Assert.False(cloud.IsAvailable(AiProviderKind.Fake));
        Assert.Empty(cloud.Models);

        var both = Deployment(("Ai:Mode", "Sparky"), ("Ai:Sparky:BaseUrl", "https://sparky.example.test/v1"), ("Ai:Sparky:ApiKey", "x"),
            ("Ai:Sparky:Models:0:Alias", "local"), ("Ai:Sparky:Models:0:Id", "local"), ("Ai:Sparky:Models:0:Specialists:0", "ProductResolver"),
            ("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real"));
        Assert.True(both.IsAvailable(AiProviderKind.Sparky));
        Assert.True(both.IsAvailable(AiProviderKind.OpenRouter));
        Assert.Equal(AiProviderKind.Sparky, both.DefaultKind);
        Assert.Single(both.Models);
    }

    [Fact]
    public async Task Router_dispatches_by_pin_provider_and_never_falls_back()
    {
        var disabled = new AiProviderRouter(Deployment(), new FakeAiProvider());
        var refused = await disabled.InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);
        Assert.Equal(AiFailureCode.Unavailable, refused.Failure?.Code);

        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, Success));
        var enabled = new AiProviderRouter(Deployment(("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real")),
            new FakeAiProvider(), Provider(handler), catalog: null);
        var invalidSlug = await enabled.InvokeAsync(Request(AiSpecialist.ProductResolver, "openrouter/auto"), default);
        Assert.Equal(AiFailureCode.Unavailable, invalidSlug.Failure?.Code);
        Assert.Empty(handler.Requests);
        var ok = await enabled.InvokeAsync(Request(AiSpecialist.ProductResolver, "acme/text-model"), default);
        Assert.Null(ok.Failure);
        // A Fake pin is served by the fake provider even though OpenRouter is enabled.
        var fakePin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.Fake, "fake-v1", "fake-v1", true, "v");
        var fake = await enabled.InvokeAsync(Request(AiSpecialist.ProductResolver, "x") with { Pin = fakePin }, default);
        Assert.Null(fake.Failure);
        Assert.Single(handler.Requests);
    }
}
