using System.Net;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// Per-specialist reasoning setting and generation budget (P1/P7), catalog capabilities and compatibility warnings (P2), the
/// reasoning-budget failure code and ledger telemetry (P4) and the protected-mode endpoint preflight (P6). Synthetic fixtures only:
/// every provider is a stub, nothing reaches the network.
/// </summary>
public sealed class AiReasoningBodyTests
{
    private const string Reply = """
        {"id":"gen-1","model":"acme/m","provider":"UpstreamCo","choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{}"}}],
         "usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}
        """;

    internal static AiModelPin Pin(AiReasoningSetting? reasoning, int? maxOutput = null, string model = "acme/m",
        AiProviderKind provider = AiProviderKind.OpenRouter)
        => new(AiSpecialist.ReceiptExtractor, provider, model, model, true, AiContracts.Receipt.Version, reasoning, maxOutput);

    private static async Task<(string Body, JsonElement Root)> SentAsync(AiModelPin pin, int maxTokens = 3000, Func<string, bool?>? supports = null)
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Reply));
        var provider = new OpenRouterProvider(new HttpClient(handler),
            () => new AiProviderConnection("https://openrouter.ai/api/v1", "key-not-real", 1), null, null, supports);
        var schema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        await provider.InvokeAsync(new AiRequest(pin, Guid.NewGuid(), "INSTRUCTIONS", schema, new AiInput("hello", []), maxTokens), default);
        // The bytes that left the process, not a .NET object graph.
        var body = handler.Requests.Single().Body;
        return (body, JsonDocument.Parse(body).RootElement.Clone());
    }

    [Fact]
    public async Task Off_is_sent_explicitly_as_enabled_false_when_the_model_supports_reasoning()
    {
        var (body, root) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.Off)), supports: _ => true);
        Assert.Contains("\"reasoning\":{\"enabled\":false}", body, StringComparison.Ordinal);
        Assert.DoesNotContain("exclude", body, StringComparison.Ordinal);
        Assert.Equal(3000, root.GetProperty("max_tokens").GetInt32());
        // Routing policy is untouched by the reasoning setting.
        var provider = root.GetProperty("provider");
        Assert.Equal((true, false, "deny", true), (provider.GetProperty("require_parameters").GetBoolean(),
            provider.GetProperty("allow_fallbacks").GetBoolean(), provider.GetProperty("data_collection").GetString(), provider.GetProperty("zdr").GetBoolean()));
    }

    [Fact]
    public async Task Off_is_still_sent_when_the_catalog_does_not_know_the_model_but_not_when_it_says_no_reasoning()
    {
        var (unknown, _) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.Off)), supports: _ => null);
        Assert.Contains("\"reasoning\":{\"enabled\":false}", unknown, StringComparison.Ordinal);
        var (none, noneRoot) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.Off)), supports: _ => false);
        Assert.False(noneRoot.TryGetProperty("reasoning", out _));
        Assert.DoesNotContain("reasoning", none, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Effort_and_budget_serialize_their_own_parameter()
    {
        var (effort, _) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.Effort, Effort: "low")));
        Assert.Contains("\"reasoning\":{\"effort\":\"low\"}", effort, StringComparison.Ordinal);
        var (budget, root) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.Budget, MaxTokens: 1024)), maxTokens: 4096);
        Assert.Contains("\"reasoning\":{\"max_tokens\":1024}", budget, StringComparison.Ordinal);
        // The top-level max_tokens is the generation budget, distinct from the reasoning budget.
        Assert.Equal(4096, root.GetProperty("max_tokens").GetInt32());
        Assert.DoesNotContain("exclude", effort + budget, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Model_default_and_legacy_pins_send_no_reasoning_key()
    {
        var (modelDefault, _) = await SentAsync(Pin(new AiReasoningSetting(AiReasoningMode.ModelDefault)), supports: _ => true);
        var (legacy, legacyRoot) = await SentAsync(Pin(null), supports: _ => true);
        Assert.DoesNotContain("reasoning", modelDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("reasoning", legacy, StringComparison.Ordinal);
        // The legacy request is the historic one: model, messages, max_tokens, response_format, provider.
        Assert.Equal(["model", "messages", "max_tokens", "response_format", "provider"],
            legacyRoot.EnumerateObject().Select(property => property.Name).ToArray());
    }

    [Fact]
    public async Task The_generation_budget_sent_is_the_pinned_one_else_the_contract_default_and_never_raised()
    {
        var seen = new List<int>();
        var provider = new Capture(request => seen.Add(request.MaxOutputTokens));
        var harness = new AiHarness(provider, NullLogger<AiHarness>.Instance);
        var input = new AiInput("x", []);
        await harness.RunAsync(AiContracts.Receipt, Pin(null, 2048), Guid.NewGuid(), input, default);
        await harness.RunAsync(AiContracts.Receipt, Pin(null), Guid.NewGuid(), input, default);
        await harness.RunAsync(AiContracts.Receipt, Pin(new AiReasoningSetting(AiReasoningMode.Off), 8000), Guid.NewGuid(), input, default);
        Assert.Equal([2048, AiContracts.Receipt.MaxOutputTokens, 8000], seen);
        // A budget failure is final: one call each, no automatic retry with a bigger budget.
        Assert.Equal(3, provider.Calls);
    }

    private sealed class Capture(Action<AiRequest> onRequest) : IAiProvider
    {
        public int Calls { get; private set; }

        public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            onRequest(request);
            return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated)));
        }
    }

    private static byte[] Answer(string finish, string content, int? reasoning, int output)
        => JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "gen-1", model = "acme/m", provider = "UpstreamCo",
            choices = new[] { new { finish_reason = finish, message = new { role = "assistant", content } } },
            usage = new
            {
                prompt_tokens = 10, completion_tokens = output, total_tokens = 10 + output,
                completion_tokens_details = reasoning is null ? (object?)null : new { reasoning_tokens = reasoning }
            }
        });

    [Fact]
    public void Length_with_no_visible_answer_and_reasoning_tokens_is_reasoning_budget_exhausted_else_truncated()
    {
        var thinking = OpenRouterProvider.Parse("acme/m", 200, null, Answer("length", "", 4096, 4096));
        Assert.Equal(AiFailureCode.ReasoningBudgetExhausted, thinking.Failure?.Code);
        // The metering of the billed call survives the failure.
        Assert.Equal((4096L, 4096L, "length"), (thinking.Usage!.ReasoningTokens, thinking.OutputTokens, thinking.Usage.FinishReason));

        Assert.Equal(AiFailureCode.Truncated, OpenRouterProvider.Parse("acme/m", 200, null, Answer("length", "{\"par", 100, 4096)).Failure?.Code);
        Assert.Equal(AiFailureCode.Truncated, OpenRouterProvider.Parse("acme/m", 200, null, Answer("length", "", 0, 4096)).Failure?.Code);
        Assert.Equal(AiFailureCode.Truncated, OpenRouterProvider.Parse("acme/m", 200, null, Answer("length", "", null, 4096)).Failure?.Code);
        Assert.Null(OpenRouterProvider.Parse("acme/m", 200, null, Answer("stop", "{}", 100, 400)).Failure);
    }

    // ---- validation of a new selection ---------------------------------------------------------------------------

    private static OpenRouterModel Model(string[] parameters, OpenRouterReasoning? reasoning = null, int? maxCompletion = 16384)
        => new("acme/m", "M", ["text"], ["text"], parameters, 128000, maxCompletion, new OpenRouterPricing(null, null, null, null, null), null,
            null, reasoning);

    private static string? Rejected(AiProviderKind provider, AiReasoningSetting? reasoning, int? max, OpenRouterModel? model, out int status)
    {
        try
        {
            AiReasoningPolicy.ResolveForSave(provider, AiSpecialist.ReceiptExtractor, reasoning, max, model);
            status = 0;
            return null;
        }
        catch (AiConfigurationException exception)
        {
            status = exception.Status;
            return exception.Code;
        }
    }

    private static readonly OpenRouterReasoning Optional = new(false, true, true, []);

    [Fact]
    public void A_new_selection_defaults_to_explicit_off_and_the_contract_budget()
    {
        var (reasoning, budget) = AiReasoningPolicy.ResolveForSave(AiProviderKind.OpenRouter, AiSpecialist.ReceiptExtractor, null, null,
            Model(["reasoning"], Optional));
        Assert.Equal(new AiReasoningSetting(AiReasoningMode.Off), reasoning);
        Assert.Equal(AiContracts.Receipt.MaxOutputTokens, budget);
        // A model with no reasoning capability at all accepts Off too (nothing is sent for it).
        Assert.Equal(AiReasoningMode.Off, AiReasoningPolicy.ResolveForSave(AiProviderKind.OpenRouter, AiSpecialist.ReceiptExtractor,
            null, null, Model([])).Reasoning!.Mode);
    }

    [Fact]
    public void Incompatible_reasoning_combinations_are_refused_with_a_sanitized_code()
    {
        var off = new AiReasoningSetting(AiReasoningMode.Off);
        // Off on a model that cannot stop reasoning.
        Assert.Equal("reasoning_off_unsupported", Rejected(AiProviderKind.OpenRouter, off, null,
            Model(["reasoning"], new OpenRouterReasoning(true, true, true, ["low"])), out var status));
        Assert.Equal(422, status);
        // Effort: no declared effort and no reasoning_effort parameter.
        Assert.Equal("reasoning_effort_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "low"), null,
            Model(["reasoning"], Optional), out _));
        Assert.Equal("reasoning_effort_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "low"), null, Model([]), out _));
        // Declared efforts are the whole list; the reasoning_effort parameter alone means low, medium and high.
        var declared = Model(["reasoning"], new OpenRouterReasoning(false, true, true, ["low", "high"]));
        Assert.Null(Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "high"), null, declared, out _));
        Assert.Equal("reasoning_effort_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "medium"), null, declared, out _));
        var byParameter = Model(["reasoning", "reasoning_effort"]);
        Assert.Null(Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "medium"), null, byParameter, out _));
        Assert.Equal("reasoning_effort_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "xhigh"), null, byParameter, out _));
        // Budget needs supports_max_tokens.
        Assert.Equal("reasoning_budget_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Budget, MaxTokens: 1024), null,
            Model(["reasoning"], new OpenRouterReasoning(false, true, false, [])), out _));
        Assert.Equal("reasoning_budget_unsupported", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Budget, MaxTokens: 1024), null,
            Model([]), out _));
        // Every mode carries exactly its own parameter.
        Assert.Equal(("reasoning_invalid", 400), (Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Off, "low"), null, Model([]), out status), status));
        Assert.Equal("reasoning_invalid", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort), null, byParameter, out _));
        Assert.Equal("reasoning_invalid", Rejected(AiProviderKind.OpenRouter, new(AiReasoningMode.Budget), null, byParameter, out _));
        Assert.Equal("reasoning_invalid", Rejected(AiProviderKind.OpenRouter, new((AiReasoningMode)99), null, byParameter, out _));
    }

    [Fact]
    public void Sparky_and_fake_accept_only_off_and_pin_nothing_so_the_deployment_flag_stays_the_only_switch()
    {
        foreach (var provider in new[] { AiProviderKind.Sparky, AiProviderKind.Fake })
        {
            Assert.Equal(("reasoning_not_supported", 422), (Rejected(provider, new(AiReasoningMode.Effort, "low"), null, null, out var status), status));
            Assert.Equal("reasoning_not_supported", Rejected(provider, new(AiReasoningMode.Budget, MaxTokens: 1024), null, null, out _));
            Assert.Equal("reasoning_not_supported", Rejected(provider, new(AiReasoningMode.ModelDefault), null, null, out _));
            Assert.Null(Rejected(provider, new(AiReasoningMode.Off), null, null, out _));
            // No per-model limit exists for a local provider: only the contract's default budget is accepted.
            Assert.Equal(("max_output_tokens_not_supported", 422), (Rejected(provider, null, 2048, null, out status), status));
            Assert.Null(Rejected(provider, null, AiContracts.Receipt.MaxOutputTokens, null, out _));
            var (reasoning, budget) = AiReasoningPolicy.ResolveForSave(provider, AiSpecialist.ReceiptExtractor, null, null, null);
            Assert.Null(reasoning);
            Assert.Equal(AiContracts.Receipt.MaxOutputTokens, budget);
        }
    }

    [Fact]
    public void Budget_values_outside_the_floor_the_ceiling_the_model_limit_or_without_output_room_are_refused()
    {
        var model = Model(["reasoning"], Optional, maxCompletion: 8192);
        Assert.Equal(("max_output_tokens_out_of_range", 400), (Rejected(AiProviderKind.OpenRouter, null, 255, model, out var status), status));
        Assert.Null(Rejected(AiProviderKind.OpenRouter, null, 256, model, out _));
        Assert.Equal("max_output_tokens_out_of_range", Rejected(AiProviderKind.OpenRouter, null, 32769, model, out _));
        Assert.Equal("max_output_tokens_out_of_range", Rejected(AiProviderKind.OpenRouter, null, 0, model, out _));
        Assert.Equal(("max_output_tokens_above_model_limit", 422), (Rejected(AiProviderKind.OpenRouter, null, 8193, model, out status), status));
        // Without an explicit value the contract default is checked against the model limit too: never silently clamped or raised.
        Assert.Equal("max_output_tokens_above_model_limit", Rejected(AiProviderKind.OpenRouter, null, null,
            Model(["reasoning"], Optional, maxCompletion: 2048), out _));
        // Local providers have no catalog limit but share the floor and ceiling.
        Assert.Equal("max_output_tokens_out_of_range", Rejected(AiProviderKind.Sparky, null, 100000, null, out _));

        var budget = (int tokens) => new AiReasoningSetting(AiReasoningMode.Budget, MaxTokens: tokens);
        Assert.Null(Rejected(AiProviderKind.OpenRouter, budget(1024), 4096, model, out _));
        Assert.Equal(("reasoning_budget_out_of_range", 400), (Rejected(AiProviderKind.OpenRouter, budget(255), 4096, model, out status), status));
        // The reasoning budget must leave room for the visible answer: strictly below the generation budget.
        Assert.Equal("reasoning_budget_leaves_no_output_room", Rejected(AiProviderKind.OpenRouter, budget(4096), 4096, model, out _));
        Assert.Equal("reasoning_budget_leaves_no_output_room", Rejected(AiProviderKind.OpenRouter, budget(3900), 4096, model, out _));
        Assert.Null(Rejected(AiProviderKind.OpenRouter, budget(3840), 4096, model, out _));
    }

    [Fact]
    public void Reasoning_codes_are_stable_text()
    {
        Assert.Equal("off", AiReasoningPolicy.Code(AiProviderKind.OpenRouter, new(AiReasoningMode.Off)));
        Assert.Equal("effort:low", AiReasoningPolicy.Code(AiProviderKind.OpenRouter, new(AiReasoningMode.Effort, "low")));
        Assert.Equal("budget:1024", AiReasoningPolicy.Code(AiProviderKind.OpenRouter, new(AiReasoningMode.Budget, MaxTokens: 1024)));
        Assert.Equal("model-default", AiReasoningPolicy.Code(AiProviderKind.OpenRouter, new(AiReasoningMode.ModelDefault)));
        Assert.Equal("legacy-unset", AiReasoningPolicy.Code(AiProviderKind.OpenRouter, null));
        Assert.Equal("sparky-deploy", AiReasoningPolicy.Code(AiProviderKind.Sparky, null));
        Assert.Equal("sparky-deploy", AiReasoningPolicy.Code(AiProviderKind.Sparky, new(AiReasoningMode.Off)));
        Assert.Null(AiReasoningPolicy.Code(AiProviderKind.Fake, null));
    }

    [Fact]
    public void A_stored_pin_round_trips_and_a_legacy_json_pin_has_no_reasoning_and_no_budget()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) }
        };
        var pinned = Pin(new AiReasoningSetting(AiReasoningMode.Budget, MaxTokens: 1024), 4096);
        Assert.Equal(pinned, JsonSerializer.Deserialize<AiModelPin>(JsonSerializer.Serialize(pinned, options), options));

        const string legacy = """{"specialist":"ReceiptExtractor","provider":"OpenRouter","model":"acme/m","serverModelId":"acme/m","structuredOutput":true,"version":"receipt-interpret-v5"}""";
        var revision = JsonSerializer.Deserialize<AiModelPin>(legacy, options)!;
        Assert.Null(revision.Reasoning);
        Assert.Null(revision.MaxOutputTokens);
    }

    // ---- catalog capabilities and compatibility warnings -------------------------------------------------------------

    internal const string ReasoningCatalog = """
        {"data":[
         {"id":"acme/think-flash","name":"Think Flash","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},
          "supported_parameters":["response_format","structured_outputs","reasoning","include_reasoning"],"context_length":131072,
          "top_provider":{"max_completion_tokens":2048},"pricing":{"prompt":"0.000001","completion":"0.000002"},
          "reasoning":{"mandatory":false,"default_enabled":true,"supports_max_tokens":true}},
         {"id":"acme/always-think","name":"Always","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":["reasoning","reasoning_effort"],"context_length":131072,"top_provider":{"max_completion_tokens":65536},
          "pricing":{"prompt":"0.000001","completion":"0.000002"},
          "reasoning":{"mandatory":true,"default_enabled":true,"supports_max_tokens":false,"supported_efforts":["low","high","BAD EFFORT"]}},
         {"id":"acme/plain","name":"Plain","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":["structured_outputs","response_format"],"context_length":32000,"pricing":{"prompt":"0.000001","completion":"0.000002"},
          "reasoning":"unexpected"}
        ]}
        """;

    [Fact]
    public void The_catalog_reasoning_object_is_parsed_and_unexpected_shapes_mean_no_capability()
    {
        var models = OpenRouterCatalog.Parse(Encoding.UTF8.GetBytes(ReasoningCatalog)).ToDictionary(model => model.Id);
        Assert.Equal(new OpenRouterReasoning(false, true, true, []), models["acme/think-flash"].Reasoning);
        // A malformed effort name is dropped, never forwarded.
        Assert.Equal(new OpenRouterReasoning(true, true, false, ["low", "high"]).SupportedEfforts, models["acme/always-think"].Reasoning!.SupportedEfforts);
        Assert.True(models["acme/always-think"].Reasoning!.Mandatory);
        Assert.Null(models["acme/plain"].Reasoning);
        Assert.False(models["acme/plain"].SupportsReasoning);
        Assert.True(models["acme/think-flash"].SupportsReasoning);

        var capability = AiReasoningPolicy.CapabilityOf(models["acme/always-think"])!;
        Assert.Equal((true, true, true, false), (capability.Supported, capability.Mandatory, capability.DefaultEnabled, capability.SupportsMaxTokens));
        Assert.Equal(["low", "high"], capability.SupportedEfforts);
    }

    [Fact]
    public void Compatibility_warns_about_default_on_reasoning_mandatory_reasoning_small_completion_limit_and_structured_outputs()
    {
        var models = OpenRouterCatalog.Parse(Encoding.UTF8.GetBytes(ReasoningCatalog)).ToDictionary(model => model.Id);
        var now = DateTimeOffset.UtcNow;
        var flash = OpenRouterCompatibility.Evaluate(models["acme/think-flash"], AiSpecialist.ReceiptExtractor, now);
        Assert.Equal(AiCompatibilityStatus.Declared, flash.Status);
        Assert.Equal([OpenRouterCompatibility.ReasoningDefaultOn, OpenRouterCompatibility.MaxCompletionBelowBudget], flash.Warnings);
        var always = OpenRouterCompatibility.Evaluate(models["acme/always-think"], AiSpecialist.ReceiptExtractor, now);
        // Mandatory reasoning is a warning, not an incompatibility: Effort and Budget remain selectable.
        Assert.Equal(AiCompatibilityStatus.Declared, always.Status);
        Assert.Equal([OpenRouterCompatibility.ReasoningMandatory, OpenRouterCompatibility.NoStructuredOutputs], always.Warnings);
        Assert.Empty(OpenRouterCompatibility.Evaluate(Model(["structured_outputs"], null, 65536), AiSpecialist.ReceiptExtractor, now).Warnings!);
    }

    // ---- protected-mode preflight ------------------------------------------------------------------------------------

    private const string ZdrList = """
        {"data":[{"name":"Acme | acme/think-flash","model_id":"acme/think-flash","pricing":{"prompt":"0.000001","completion":"0.000002"},
          "provider_name":"Acme","supported_parameters":["max_tokens","response_format","structured_outputs","reasoning"]}]}
        """;

    private static OpenRouterCatalog LoadedCatalog(out OpenRouterTests.StubHandler handler)
    {
        handler = new OpenRouterTests.StubHandler(request => OpenRouterTests.Json(HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal) ? ZdrList : ReasoningCatalog));
        return new OpenRouterCatalog(new HttpClient(handler), "key-not-real", new OpenRouterTests.ManualClock());
    }

    [Fact]
    public async Task Protected_preflight_refuses_a_model_without_a_zdr_endpoint_and_stays_permissive_when_unsure()
    {
        var catalog = LoadedCatalog(out _);
        // Nothing cached yet: unknown, so the call is sent (OpenRouter's routing stays the authority).
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        await catalog.GetAsync(default);
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/think-flash", AiDataMode.Protected, default));
        // Known model, public ZDR list known, no endpoint for it.
        Assert.False(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        Assert.False(await catalog.HasCompliantEndpointAsync("acme/always-think", AiDataMode.Protected, default));
        // The explicit permissive choice and a model the catalog does not list are never refused here.
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Permissive, default));
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/not-listed", AiDataMode.Protected, default));
    }

    [Fact]
    public void A_version_pinned_permaslug_belongs_to_the_model_but_a_different_model_does_not()
    {
        Assert.True(OpenRouterDataPolicy.ModelMatches("acme/m", "acme/m", null));
        Assert.True(OpenRouterDataPolicy.ModelMatches("acme/m-20261201", "acme/m", null));
        Assert.True(OpenRouterDataPolicy.ModelMatches("acme/m-2026-12-01", "acme/m", null));
        Assert.True(OpenRouterDataPolicy.ModelMatches("acme/m-2026-12-01", "acme/other", "acme/m"));
        Assert.False(OpenRouterDataPolicy.ModelMatches("acme/m-mini", "acme/m", null));
        Assert.False(OpenRouterDataPolicy.ModelMatches("acme/m-2", "acme/m", null));
        Assert.False(OpenRouterDataPolicy.ModelMatches("acme/mx", "acme/m", null));
    }

    [Fact]
    public async Task The_preflight_never_blocks_on_a_stale_catalog_or_an_unavailable_zdr_list_and_remembers_the_failure()
    {
        var clock = new OpenRouterTests.ManualClock();
        var catalogUp = true;
        var zdrRequests = 0;
        var handler = new OpenRouterTests.StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal))
            {
                zdrRequests++;
                return OpenRouterTests.Json(HttpStatusCode.InternalServerError, "{}");
            }
            return catalogUp ? OpenRouterTests.Json(HttpStatusCode.OK, ReasoningCatalog) : OpenRouterTests.Json(HttpStatusCode.ServiceUnavailable, "{}");
        });
        var catalog = new OpenRouterCatalog(new HttpClient(handler), "key-not-real", clock);
        await catalog.GetAsync(default);

        // The ZDR list cannot be fetched: unknown, so the call is sent, and the failure is not re-fetched on every call.
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        Assert.Equal(1, zdrRequests);

        // A stale catalog (the last refresh failed) is no basis for a refusal either, even with a good ZDR list.
        var good = new OpenRouterTests.StubHandler(request => OpenRouterTests.Json(HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal) ? ZdrList : ReasoningCatalog));
        var staleCatalog = new OpenRouterCatalog(new HttpClient(good), "key-not-real", clock);
        await staleCatalog.GetAsync(default);
        Assert.False(await staleCatalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        good.Respond = _ => OpenRouterTests.Json(HttpStatusCode.ServiceUnavailable, "{}");
        clock.Advance(OpenRouterCatalog.Ttl + TimeSpan.FromSeconds(1));
        await staleCatalog.GetAsync(default);
        Assert.True(staleCatalog.Current!.Stale);
        Assert.True(await staleCatalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
    }

    [Fact]
    public async Task A_zdr_list_that_times_out_is_remembered_so_later_calls_do_not_wait_again()
    {
        var zdrRequests = 0;
        var handler = new HangingZdrHandler(() => zdrRequests++);
        var catalog = new OpenRouterCatalog(new HttpClient(handler), "key-not-real", new OpenRouterTests.ManualClock());
        await catalog.GetAsync(default);

        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await catalog.HasCompliantEndpointAsync("acme/plain", AiDataMode.Protected, default));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Equal(1, zdrRequests);
    }

    private sealed class HangingZdrHandler(Action onZdr) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal))
            {
                onZdr();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return OpenRouterTests.Json(HttpStatusCode.OK, ReasoningCatalog);
        }
    }

    [Fact]
    public async Task A_failed_preflight_sends_nothing_and_never_falls_back()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Reply));
        AiDataMode? asked = null;
        var provider = new OpenRouterProvider(new HttpClient(handler),
            () => new AiProviderConnection("https://openrouter.ai/api/v1", "key-not-real", 1), null, null, null,
            (model, mode, _) => { asked = mode; return Task.FromResult(false); });
        var trace = new AiDispatchTrace();
        var schema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        var result = await provider.InvokeAsync(new AiRequest(Pin(new AiReasoningSetting(AiReasoningMode.Off)), Guid.NewGuid(), "I", schema,
            new AiInput("x", []), 3000, Trace: trace), default);

        Assert.Equal(AiFailureCode.NoCompliantEndpoint, result.Failure?.Code);
        Assert.Empty(handler.Requests);
        Assert.Equal(AiDataMode.Protected, asked);
        // Nothing left the process: the trace records no policy.
        Assert.Null(trace.DataPolicy);
    }
}

/// <summary>Ledger telemetry (P4) and the contract verification (P2) on a migrated disposable database.</summary>
public sealed class AiReasoningLedgerTests(UsageDatabase db) : IClassFixture<UsageDatabase>
{
    private const string Receipt = """
        {"facts":{"merchant":null,"legalName":null,"vatNumber":null,"address":null,"date":null,"time":null,"number":null,
                  "currency":null,"total":{"refs":["L8"],"token":"N9"}},
         "events":[{"kind":"Item","refs":["L5"],"amount":"N4","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null},
                   {"kind":"Item","refs":["L6"],"amount":"N5","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null},
                   {"kind":"Item","refs":["L7"],"amount":"N8","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null}]}
        """;
    private static readonly AiInput Text = new("SYNTHETIC INPUT", []);

    private sealed class Scripted(Func<AiRequest, AiProviderResult> script) : IAiProvider
    {
        public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken) => Task.FromResult(script(request));
    }

    private static AiUsageMetadata Usage(long? reasoning, string finish = "stop") => new("vendor/actual", "UpstreamCo", null, TotalTokens: 150,
        ReasoningTokens: reasoning, CostUsd: 0.001m, FinishReason: finish);

    [PostgresFact]
    public async Task The_ledger_records_what_was_requested_and_the_derived_visible_tokens()
    {
        var operation = Guid.NewGuid();
        var pin = AiReasoningBodyTests.Pin(new AiReasoningSetting(AiReasoningMode.Effort, "low"), 2048);
        var result = await db.Harness(new Scripted(_ => new AiProviderResult(Receipt, null, 100, 50, Usage(20))))
            .RunAsync(AiContracts.Receipt, pin, operation, Text, default);

        Assert.Null(result.Failure);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((2048, "effort:low", 30L, false), (row.MaxOutputTokensRequested, row.ReasoningRequested, row.VisibleOutputTokens, row.VisibleOutputMeasured));
        // Requested vs effective model, revision metering and finish reason stay filled as before.
        Assert.Equal(("acme/m", "vendor/actual", "stop"), (row.RequestedModel, row.ActualModel, row.FinishReason));
        Assert.Equal((50L, 20L), (row.OutputTokens, row.ReasoningTokens));
    }

    [PostgresFact]
    public async Task Legacy_sparky_and_fake_pins_are_recorded_with_their_own_codes_and_the_contract_budget()
    {
        var provider = new Scripted(_ => new AiProviderResult(Receipt, null, 10, 5, Usage(null)));
        var harness = db.Harness(provider);
        var legacy = Guid.NewGuid();
        var sparky = Guid.NewGuid();
        var fake = Guid.NewGuid();
        await harness.RunAsync(AiContracts.Receipt, AiReasoningBodyTests.Pin(null), legacy, Text, default);
        await harness.RunAsync(AiContracts.Receipt, AiReasoningBodyTests.Pin(null, provider: AiProviderKind.Sparky), sparky, Text, default);
        await harness.RunAsync(AiContracts.Receipt, AiReasoningBodyTests.Pin(null, provider: AiProviderKind.Fake), fake, Text, default);

        var legacyRow = Assert.Single(await db.RowsAsync(legacy));
        Assert.Equal(("legacy-unset", AiContracts.Receipt.MaxOutputTokens), (legacyRow.ReasoningRequested, legacyRow.MaxOutputTokensRequested));
        // No reasoning figure reported: the visible share is unknown, never guessed.
        Assert.Equal((null, null), (legacyRow.VisibleOutputTokens, legacyRow.VisibleOutputMeasured));
        Assert.Equal("sparky-deploy", Assert.Single(await db.RowsAsync(sparky)).ReasoningRequested);
        Assert.Null(Assert.Single(await db.RowsAsync(fake)).ReasoningRequested);
    }

    [PostgresFact]
    public async Task A_reasoning_budget_failure_is_metered_with_its_code_and_a_zero_visible_answer()
    {
        var operation = Guid.NewGuid();
        var pin = AiReasoningBodyTests.Pin(new AiReasoningSetting(AiReasoningMode.ModelDefault));
        var provider = new Scripted(_ => AiProviderResult.Failed(new AiFailure(AiFailureCode.ReasoningBudgetExhausted), 100, 4096,
            Usage(4096, "length")));
        var result = await db.Harness(provider).RunAsync(AiContracts.Receipt, pin, operation, Text, default);

        Assert.Equal(AiFailureCode.ReasoningBudgetExhausted, result.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal(("ReasoningBudgetExhausted", "length", "model-default", 0L, false),
            (row.ErrorCode, row.FinishReason, row.ReasoningRequested, row.VisibleOutputTokens, row.VisibleOutputMeasured));
        Assert.Equal(AiProviderOutcome.Failed, row.ProviderOutcome);
    }

    [PostgresFact]
    public async Task A_preflight_refusal_is_recorded_as_not_dispatched_with_no_cost()
    {
        var operation = Guid.NewGuid();
        var provider = new Scripted(_ => AiProviderResult.Failed(new AiFailure(AiFailureCode.NoCompliantEndpoint, Detail: "preflight no_zdr_endpoint")));
        var result = await db.Harness(provider).RunAsync(AiContracts.Receipt, AiReasoningBodyTests.Pin(new AiReasoningSetting(AiReasoningMode.Off)),
            operation, Text, default);

        Assert.Equal(AiFailureCode.NoCompliantEndpoint, result.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiProviderOutcome.NotDispatched, AiCostStatus.NotApplicable, "NoCompliantEndpoint", null), (row.ProviderOutcome, row.CostStatus,
            row.ErrorCode, row.DataPolicy));
        Assert.Null(row.LatencyMs);
    }

    [PostgresFact]
    public async Task Verification_shares_the_probe_limiter_in_progress_and_rate_limited_are_429_codes()
    {
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Envelope("stop", Receipt, 0, 10)));
        await using var scope = db.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var clock = new OpenRouterTests.ManualClock();
        var catalog = new OpenRouterCatalog(new HttpClient(new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Catalog))),
            "k-not-real", clock);
        var router = new AiProviderRouter(OpenRouterTests.Deployment(CloudConfig), new FakeAiProvider(),
            new OpenRouterProvider(new HttpClient(chat), () => new AiProviderConnection("https://openrouter.ai/api/v1", "k", 0)), catalog);
        var throttle = new AiProbeThrottle();
        var verification = new AiContractVerification(new AiConfigurationStore(context, router, clock), router, db.Recorder(), clock, throttle,
            NullLogger<AiContractVerification>.Instance);

        async Task<(string Code, int Status)> FailureAsync()
        {
            var exception = await Assert.ThrowsAsync<AiConfigurationException>(() => verification.RunAsync(AiSpecialist.ReceiptExtractor,
                AiProviderKind.OpenRouter, "acme/think-flash", null, null, default));
            return (exception.Code, exception.Status);
        }
        await throttle.Gate.WaitAsync();
        Assert.Equal(("probe_in_progress", 429), await FailureAsync());
        throttle.Gate.Release();

        Assert.True((await verification.RunAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "acme/think-flash",
            new AiReasoningSetting(AiReasoningMode.Budget, MaxTokens: 512), 2048, default)).Passed);
        Assert.Equal(("probe_rate_limited", 429), await FailureAsync());
        Assert.Single(chat.Requests);
    }

    [PostgresFact]
    public async Task Inconsistent_visible_token_columns_are_refused_by_the_database()
    {
        await using var scope = db.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var id = Guid.NewGuid();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO processing.ai_usage_calls (id, operation_kind, operation_id, contract_version, specialist, provider, requested_model,
                cost_status, provider_outcome, started_at, visible_output_tokens)
            VALUES ({id}, 'Direct', {id}, 'v', 'ReceiptExtractor', 'OpenRouter', 'm', 'Pending', 'Pending', now(), 5)
            """));
        Assert.Contains("ck_ai_usage_calls_visible_tokens", exception.ToString(), StringComparison.Ordinal);
    }

    // ---- contract verification ------------------------------------------------------------------------------------

    private static readonly (string, string?)[] CloudConfig = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real")];

    private static string Envelope(string finish, string content, int reasoning, int output) => JsonSerializer.Serialize(new
    {
        id = "gen-" + Guid.NewGuid().ToString("N"), model = "acme/think-flash", provider = "UpstreamCo",
        choices = new[] { new { finish_reason = finish, message = new { role = "assistant", content } } },
        usage = new
        {
            prompt_tokens = 300, completion_tokens = output, total_tokens = 300 + output, cost = 0.0004,
            completion_tokens_details = new { reasoning_tokens = reasoning }
        }
    });

    private static readonly string Catalog = """
        {"data":[{"id":"acme/think-flash","name":"Think Flash","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},
          "supported_parameters":["response_format","structured_outputs","reasoning"],"context_length":131072,
          "top_provider":{"max_completion_tokens":16384},"pricing":{"prompt":"0.000001","completion":"0.000002"},
          "reasoning":{"mandatory":false,"default_enabled":true,"supports_max_tokens":true}},
         {"id":"acme/always-think","name":"Always","architecture":{"input_modalities":["text"],"output_modalities":["text"]},
          "supported_parameters":["reasoning","structured_outputs"],"context_length":131072,"top_provider":{"max_completion_tokens":16384},
          "pricing":{"prompt":"0.000001","completion":"0.000002"},"reasoning":{"mandatory":true,"default_enabled":true,"supports_max_tokens":true}}]}
        """;

    private AiContractVerification Verification(OpenRouterTests.StubHandler chat, out AiConfigurationStore store, AsyncServiceScope scope)
    {
        var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var clock = new OpenRouterTests.ManualClock();
        var catalog = new OpenRouterCatalog(new HttpClient(new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Catalog))),
            "k-not-real", clock);
        var openRouter = new OpenRouterProvider(new HttpClient(chat), () => new AiProviderConnection("https://openrouter.ai/api/v1", "k", 0),
            null, null, catalog.SupportsReasoning);
        var router = new AiProviderRouter(OpenRouterTests.Deployment(CloudConfig), new FakeAiProvider(), openRouter, catalog);
        store = new AiConfigurationStore(context, router, clock);
        return new AiContractVerification(store, router, db.Recorder(), clock, new AiProbeThrottle(), NullLogger<AiContractVerification>.Instance);
    }

    [PostgresFact]
    public async Task Verification_sends_the_pinned_reasoning_and_budget_with_a_synthetic_input_and_reports_the_headroom()
    {
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Envelope("stop", Receipt, 0, 900)));
        await using var scope = db.Services.CreateAsyncScope();
        var verification = Verification(chat, out _, scope);

        var result = await verification.RunAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "acme/think-flash", null, null, default);

        Assert.True(result.Passed, result.FailureCode);
        Assert.Equal(("contract-verification", "stop", true, "off", 4096), (result.Kind, result.FinishReason, result.SchemaValid, result.Reasoning, result.MaxOutputTokens));
        Assert.Equal((900L, 0L, 900L, 3196L, 78), (result.OutputTokens, result.ReasoningTokens, result.VisibleOutputTokens, result.HeadroomTokens, result.HeadroomPercent));
        Assert.Equal(false, result.VisibleOutputMeasured);
        Assert.Empty(result.Warnings);
        Assert.All(result.Checks, check => Assert.True(check.Passed, check.Name));

        // One billed call, with the synthetic receipt in the production prompt format and the pinned parameters on the wire.
        var body = Assert.Single(chat.Requests).Body;
        Assert.Contains("\"reasoning\":{\"enabled\":false}", body, StringComparison.Ordinal);
        Assert.Contains("\"max_tokens\":4096", body, StringComparison.Ordinal);
        Assert.Contains("SUPERMERCATO ESEMPIO SRL", body, StringComparison.Ordinal);
        Assert.Contains("L1", body, StringComparison.Ordinal);

        // Metered in the ledger as a verification, with the requested reasoning and budget.
        await using var check = db.Services.CreateAsyncScope();
        var rows = await check.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiUsageCall>().AsNoTracking()
            .Where(row => row.OperationKind == AiOperationKind.Verification && row.RequestedModel == "acme/think-flash" && row.ReasoningRequested == "off").ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal((4096, "off", "Validated", AiProviderOutcome.Succeeded), (row.MaxOutputTokensRequested, row.ReasoningRequested,
            row.ValidationOutcome, row.ProviderOutcome));
    }

    [PostgresFact]
    public async Task Verification_reports_a_budget_eaten_by_reasoning_as_a_failed_verdict()
    {
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Envelope("length", "", 2048, 2048)));
        await using var scope = db.Services.CreateAsyncScope();
        var verification = Verification(chat, out _, scope);

        var result = await verification.RunAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "acme/think-flash",
            new AiReasoningSetting(AiReasoningMode.Budget, MaxTokens: 1024), 2048, default);

        Assert.False(result.Passed);
        Assert.Equal(("ReasoningBudgetExhausted", "length", false, "budget:1024"), (result.FailureCode, result.FinishReason, result.SchemaValid, result.Reasoning));
        Assert.Equal((2048L, 2048L, 0L, 0L, 0), (result.OutputTokens, result.ReasoningTokens, result.VisibleOutputTokens, result.HeadroomTokens, result.HeadroomPercent));
        Assert.Contains("budget_exhausted", result.Warnings);
        Assert.Contains("reasoning_over_half_of_output", result.Warnings);
        Assert.Contains("\"reasoning\":{\"max_tokens\":1024}", Assert.Single(chat.Requests).Body, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Verification_refuses_incompatible_settings_before_any_billed_call()
    {
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, Envelope("stop", Receipt, 0, 10)));
        await using var scope = db.Services.CreateAsyncScope();
        var verification = Verification(chat, out _, scope);

        async Task<string> CodeAsync(AiSpecialist specialist, AiProviderKind provider, string model, AiReasoningSetting? reasoning, int? max)
            => (await Assert.ThrowsAsync<AiConfigurationException>(() => verification.RunAsync(specialist, provider, model, reasoning, max, default))).Code;
        Assert.Equal("reasoning_off_unsupported", await CodeAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "acme/always-think", null, null));
        Assert.Equal("max_output_tokens_out_of_range", await CodeAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "acme/think-flash", null, 10));
        Assert.Equal("verification_specialist_unsupported", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/think-flash", null, null));
        Assert.Equal("verification_provider_unsupported", await CodeAsync(AiSpecialist.ReceiptExtractor, AiProviderKind.Sparky, "local", null, null));
        Assert.Empty(chat.Requests);
    }

    // ---- migration ------------------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task The_telemetry_migration_applies_on_top_of_the_released_chain_and_keeps_existing_rows()
    {
        var configured = Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)!;
        var builder = new NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_r{Guid.NewGuid():N}";
        BasketDbContext Context() => new(new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(builder.ConnectionString, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options);
        try
        {
            await using (var before = Context()) await before.GetService<IMigrator>().MigrateAsync("20261205011424_AttestationAudit");
            var id = Guid.NewGuid();
            await using (var seed = Context())
            {
                await seed.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO processing.ai_usage_calls (id, operation_kind, operation_id, contract_version, specialist, provider, requested_model,
                        cost_status, provider_outcome, started_at, reasoning_tokens)
                    VALUES ({id}, 'Direct', {id}, 'receipt-interpret-v5', 'ReceiptExtractor', 'OpenRouter', 'acme/m', 'Reported', 'Succeeded', now(), 7)
                    """);
            }
            await using (var migrate = Context()) await migrate.Database.MigrateAsync();
            await using var after = Context();
            Assert.Empty(await after.Database.GetPendingMigrationsAsync());
            var row = await after.Set<AiUsageCall>().AsNoTracking().SingleAsync(call => call.Id == id);
            // Old rows keep their data and the new columns are simply unknown.
            Assert.Equal((null, null, null, null), (row.MaxOutputTokensRequested, row.ReasoningRequested, row.VisibleOutputTokens, row.VisibleOutputMeasured));
            Assert.Equal(("acme/m", 7L), (row.RequestedModel, row.ReasoningTokens));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var cleanup = Context();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
