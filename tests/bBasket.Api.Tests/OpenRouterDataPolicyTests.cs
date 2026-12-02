using System.Net;
using bBasket.Infrastructure.Ai;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Issue #2: reason of an OpenRouter refusal and advisory ZDR check. Synthetic fixtures only, nothing reaches the network.</summary>
public sealed class OpenRouterDataPolicyTests
{
    private const string NoZdrEndpoint = """
        {"error":{"code":404,"message":"No endpoints found matching your data policy (Zero data retention). Configure: https://openrouter.ai/settings/privacy",
         "metadata":{"provider_name":null,"raw":"PROMPT ECHO receipt text sk-or-v1-0123456789abcdef"}}}
        """;

    [Fact]
    public void A_404_for_the_data_policy_is_a_specific_non_transient_failure_with_a_sanitized_reason()
    {
        var result = OpenRouterProvider.Parse("acme/text-model:free", 404, null, System.Text.Encoding.UTF8.GetBytes(NoZdrEndpoint));

        var failure = Assert.IsType<AiFailure>(result.Failure);
        Assert.Equal(AiFailureCode.NoCompliantEndpoint, failure.Code);
        Assert.False(failure.Transient);
        // The result carries status and code only (OR02 invariant: no upstream text in Detail); the message goes to the log.
        Assert.Equal("openrouter http=404 code=404", failure.Detail);
    }

    [Theory]
    [InlineData("No endpoints found that can handle the requested parameters.")]
    [InlineData("No allowed providers are available for the selected model.")]
    public void Other_no_endpoint_answers_of_the_policy_are_recognized(string message)
    {
        var body = "{\"error\":{\"code\":404,\"message\":\"" + message + "\"}}";
        var result = OpenRouterProvider.Parse("acme/m", 404, null, System.Text.Encoding.UTF8.GetBytes(body));
        Assert.Equal(AiFailureCode.NoCompliantEndpoint, result.Failure!.Code);
    }

    [Fact]
    public void An_unknown_model_and_other_errors_keep_their_code_and_gain_the_reason()
    {
        var missing = OpenRouterProvider.Parse("acme/m", 404, null,
            System.Text.Encoding.UTF8.GetBytes("""{"error":{"code":404,"message":"acme/m is not a valid model ID"}}"""));
        Assert.Equal(AiFailureCode.Unavailable, missing.Failure!.Code);
        Assert.Equal("openrouter http=404 code=404", missing.Failure.Detail);

        var limited = OpenRouterProvider.Parse("acme/m", 429, null,
            System.Text.Encoding.UTF8.GetBytes("""{"error":{"code":429,"message":"Rate limit exceeded","metadata":{"provider_name":"Acme"}}}"""));
        Assert.Equal((AiFailureCode.RateLimited, true), (limited.Failure!.Code, limited.Failure.Transient));
        Assert.Equal("openrouter http=429 code=429 provider=Acme", limited.Failure.Detail);

        var html = OpenRouterProvider.Parse("acme/m", 502, null, "<html>bad gateway</html>"u8.ToArray());
        Assert.Equal("openrouter http=502", html.Failure!.Detail);
    }

    [Fact]
    public void A_200_carrying_the_policy_error_is_recognized_too()
    {
        var result = OpenRouterProvider.Parse("acme/m", 200, null,
            System.Text.Encoding.UTF8.GetBytes("""{"error":{"code":404,"message":"No endpoints found matching your data policy"}}"""));
        Assert.Equal(AiFailureCode.NoCompliantEndpoint, result.Failure!.Code);
        Assert.Equal("openrouter http=200 code=404", result.Failure.Detail);
    }

    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Level, string Text)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task The_refusal_reason_is_logged_sanitized_without_the_raw_upstream_body_or_the_key()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.NotFound, NoZdrEndpoint));
        var logger = new ListLogger();
        var provider = new OpenRouterProvider(new HttpClient(handler),
            () => new AiProviderConnection("https://openrouter.ai/api/v1", "sk-or-v1-configuredkey000", 1), null, logger);
        var pin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "acme/vl:free", "acme/vl:free", true,
            AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter));
        var request = new AiRequest(pin, Guid.NewGuid(), "instructions", System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
            new AiInput("PRINTED RECEIPT TEXT", []), 64);

        var result = await provider.InvokeAsync(request, default);

        Assert.Equal(AiFailureCode.NoCompliantEndpoint, result.Failure!.Code);
        var (level, text) = Assert.Single(logger.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, level);
        Assert.Contains("NoCompliantEndpoint", text);
        Assert.Contains("acme/vl:free", text);
        Assert.Contains("openrouter http=404 code=404 message=\"No endpoints found matching your data policy (Zero data retention).", text);
        Assert.DoesNotContain("PROMPT ECHO", text);
        Assert.DoesNotContain("PRINTED RECEIPT TEXT", text);
        Assert.DoesNotContain("sk-or-v1", text);
        Assert.DoesNotContain("configuredkey", text);
    }

    [Fact]
    public async Task A_successful_call_logs_nothing()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK,
            """{"id":"gen-1","model":"acme/vl","choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}"""));
        var logger = new ListLogger();
        var provider = new OpenRouterProvider(new HttpClient(handler),
            () => new AiProviderConnection("https://openrouter.ai/api/v1", "key-not-real", 1), null, logger);
        var pin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/vl", "acme/vl", true,
            AiContracts.VersionFor(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter));
        var result = await provider.InvokeAsync(new AiRequest(pin, Guid.NewGuid(), "i",
            System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(), new AiInput("x", []), 64), default);
        Assert.Null(result.Failure);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void Sanitize_flattens_redacts_and_bounds_the_message()
    {
        var text = OpenRouterProvider.Sanitize("line one\n\tline \"two\" key sk-or-v1-abcdef0123456789 end" + new string('x', 300), 60)!;
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain("sk-or-v1-abcdef", text);
        Assert.Contains("[redacted]", text);
        Assert.Contains("'two'", text);
        Assert.Equal(61, text.Length);
        Assert.Null(OpenRouterProvider.Sanitize("  ", 10));
    }

    private const string ZdrJson = """
        {"data":[
         {"name":"Acme | acme/text-model","model_id":"acme/text-model","model_name":"Text","pricing":{"prompt":"0.000001","completion":"0.000002"},
          "provider_name":"Acme","tag":"acme","supported_parameters":["max_tokens","temperature","response_format","structured_outputs"]},
         {"name":"Other | acme/vision-model-2025","model_id":"acme/vision-model-2025","model_name":"Vision","pricing":{"prompt":"0.1","completion":"0.1"},
          "provider_name":"Other","tag":"other","supported_parameters":["max_tokens"]}
        ]}
        """;

    private static OpenRouterModel Model(string id, string[] parameters, string? slug = null)
        => new(id, id, ["text"], ["text"], parameters, 32000, null, new OpenRouterPricing(null, null, null, null, null), null, slug);

    [Fact]
    public void A_free_variant_without_a_zero_priced_zdr_endpoint_is_flagged_and_the_paid_variant_is_compliant()
    {
        var zdr = OpenRouterCatalog.ParseZdr(System.Text.Encoding.UTF8.GetBytes(ZdrJson));
        Assert.NotNull(zdr);
        string[] parameters = ["temperature", "response_format", "structured_outputs"];

        Assert.Equal(new AiDataPolicy(AiDataPolicyStatus.NoCompliantEndpoint, "no_zdr_endpoint_free_variant"),
            OpenRouterDataPolicy.Evaluate(Model("acme/text-model:free", parameters), zdr));
        Assert.Equal(new AiDataPolicy(AiDataPolicyStatus.Compliant, null),
            OpenRouterDataPolicy.Evaluate(Model("acme/text-model", parameters), zdr));
        // Other routing variants (":nitro") use the same paid endpoints.
        Assert.Equal(AiDataPolicyStatus.Compliant, OpenRouterDataPolicy.Evaluate(Model("acme/text-model:nitro", parameters), zdr).Status);
        Assert.Equal(new AiDataPolicy(AiDataPolicyStatus.NoCompliantEndpoint, "no_zdr_endpoint"),
            OpenRouterDataPolicy.Evaluate(Model("acme/unknown", parameters), zdr));
    }

    [Fact]
    public void The_zdr_endpoint_must_accept_the_parameters_the_adapter_sends_and_the_permaslug_is_matched()
    {
        var zdr = OpenRouterCatalog.ParseZdr(System.Text.Encoding.UTF8.GetBytes(ZdrJson));
        Assert.Equal(new AiDataPolicy(AiDataPolicyStatus.NoCompliantEndpoint, "zdr_endpoint_parameters_unsupported"),
            OpenRouterDataPolicy.Evaluate(Model("acme/vision-model", ["response_format"], slug: "acme/vision-model-2025"), zdr));
    }

    [Fact]
    public void An_unknown_or_unexpected_zdr_list_never_produces_a_warning()
    {
        Assert.Equal(AiDataPolicyStatus.Unknown, OpenRouterDataPolicy.Evaluate(Model("acme/m:free", []), null).Status);
        Assert.Null(OpenRouterCatalog.ParseZdr(System.Text.Encoding.UTF8.GetBytes(OpenRouterTests.CatalogJson)));
        Assert.Null(OpenRouterCatalog.ParseZdr("not json"u8.ToArray()));
        Assert.Null(OpenRouterCatalog.ParseZdr("""{"items":[]}"""u8.ToArray()));
        Assert.Empty(OpenRouterCatalog.ParseZdr("""{"data":[]}"""u8.ToArray())!);
    }

    [Fact]
    public async Task The_zdr_list_is_cached_separately_failures_are_unknown_and_a_reset_forgets_it()
    {
        var clock = new OpenRouterTests.ManualClock();
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-not-real", 1);
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, ZdrJson));
        var catalog = new OpenRouterCatalog(new HttpClient(handler), () => connection, clock);

        Assert.Equal(2, (await catalog.GetZdrEndpointsAsync(default))!.Count);
        Assert.Equal(2, (await catalog.GetZdrEndpointsAsync(default))!.Count);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(("https://openrouter.ai/api/v1/endpoints/zdr", "Bearer key-not-real"), (request.Uri!.ToString(), request.Authorization));
        // The model list is untouched by the ZDR read.
        Assert.Null(catalog.Current);

        catalog.Reset();
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.InternalServerError, "{}");
        Assert.Null(await catalog.GetZdrEndpointsAsync(default));
        Assert.Null(await catalog.GetZdrEndpointsAsync(default));
        Assert.Equal(2, handler.Requests.Count);
        handler.Respond = _ => throw new HttpRequestException("down");
        clock.Advance(OpenRouterCatalog.MinRefreshInterval);
        Assert.Null(await catalog.GetZdrEndpointsAsync(default));

        connection = null;
        catalog.Reset();
        Assert.Null(await catalog.GetZdrEndpointsAsync(default));
        Assert.Equal(3, handler.Requests.Count);
    }
}
