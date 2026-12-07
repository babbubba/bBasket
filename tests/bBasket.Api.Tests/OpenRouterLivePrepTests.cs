using System.Globalization;
using System.Net;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>OR08 live preparation: every test uses a stub handler or a scripted lookup, nothing reaches the network.</summary>
public sealed class OpenRouterLookupTests
{
    private static OpenRouterGenerationLookup Lookup(OpenRouterTests.StubHandler handler)
        => new(new HttpClient(handler), "test-key-not-real");

    [Fact]
    public async Task Generation_lookup_reads_cost_tokens_model_and_sends_the_key_only_as_a_bearer_header()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, """
            {"data":{"id":"gen-1","total_cost":0.00123,"upstream_inference_cost":null,"tokens_prompt":120,"tokens_completion":30,
             "native_tokens_reasoning":7,"native_tokens_cached":4,"model":"acme/vision-model","provider_name":"UpstreamCo"}}
            """));
        var result = await Lookup(handler).LookupAsync("gen-1", default);

        Assert.Equal(AiLookupStatus.Found, result.Status);
        Assert.Equal((0.00123m, null, 120L, 30L, 7L, 4L, "acme/vision-model", "UpstreamCo"),
            (result.Details!.CostUsd, result.Details.UpstreamCostUsd, result.Details.InputTokens, result.Details.OutputTokens,
                result.Details.ReasoningTokens, result.Details.CachedTokens, result.Details.ActualModel, result.Details.UpstreamProvider));
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal("https://openrouter.ai/api/v1/generation?id=gen-1", sent.Uri!.AbsoluteUri);
        Assert.Equal("Bearer test-key-not-real", sent.Authorization);
        Assert.DoesNotContain("test-key", sent.Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generation_lookup_distinguishes_zero_from_missing_and_not_found_from_outage()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, """{"data":{"total_cost":0}}"""));
        var lookup = Lookup(handler);
        var free = await lookup.LookupAsync("gen-free", default);
        Assert.Equal((AiLookupStatus.Found, 0m), (free.Status, free.Details!.CostUsd));

        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.OK, """{"data":{"model":"acme/vision-model"}}""");
        Assert.Equal(AiLookupStatus.Unavailable, (await lookup.LookupAsync("gen-nocost", default)).Status);
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.NotFound, """{"error":{"code":404}}""");
        Assert.Equal(AiLookupStatus.NotFound, (await lookup.LookupAsync("gen-missing", default)).Status);
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.InternalServerError, "oops");
        Assert.Equal(AiLookupStatus.Unavailable, (await lookup.LookupAsync("gen-down", default)).Status);
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.OK, "not json");
        Assert.Equal(AiLookupStatus.Unavailable, (await lookup.LookupAsync("gen-garbled", default)).Status);
        handler.Respond = _ => throw new HttpRequestException("network");
        Assert.Equal(AiLookupStatus.Unavailable, (await lookup.LookupAsync("gen-offline", default)).Status);
    }

    [Fact]
    public async Task Generation_ids_that_are_not_plain_tokens_never_reach_the_network()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}"));
        foreach (var id in new[] { "", "a b", "gen/../key", "gen?x=1", "gen&id=2", new string('a', 129) })
            Assert.Equal(AiLookupStatus.NotFound, (await Lookup(handler).LookupAsync(id, default)).Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Key_status_reads_consumption_and_the_key_limit_without_exposing_the_key()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, """
            {"data":{"label":"sk-or-v1-not-returned","usage":1.25,"usage_daily":0.5,"usage_monthly":1.25,"limit":5,"limit_remaining":3.75,"is_free_tier":false}}
            """));
        var status = await Lookup(handler).GetKeyStatusAsync(default);

        Assert.Equal((1.25m, 0.5m, 1.25m, 5m, 3.75m, false),
            (status!.UsageUsd, status.UsageDailyUsd, status.UsageMonthlyUsd, status.LimitUsd, status.LimitRemainingUsd, status.IsFreeTier));
        Assert.DoesNotContain("sk-or", status.ToString(), StringComparison.Ordinal);
        Assert.Equal("https://openrouter.ai/api/v1/key", Assert.Single(handler.Requests).Uri!.AbsoluteUri);
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.Unauthorized, "{}");
        Assert.Null(await Lookup(handler).GetKeyStatusAsync(default));
    }

    [Fact]
    public void Deployments_without_the_cloud_provider_get_the_no_op_lookup()
    {
        Assert.False(new NoopAiGenerationCostLookup().Available);
        Assert.True(Lookup(new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}"))).Available);
    }
}

public sealed class OpenRouterReconciliationTests(UsageDatabase db) : IClassFixture<UsageDatabase>
{
    private sealed class ScriptedLookup(Func<string, AiGenerationLookupResult> script) : IAiGenerationCostLookup
    {
        public List<string> Asked { get; } = [];
        public bool Available => true;
        public Task<AiGenerationLookupResult> LookupAsync(string generationId, CancellationToken cancellationToken)
        {
            Asked.Add(generationId);
            return Task.FromResult(script(generationId));
        }
        public Task<AiKeyStatus?> GetKeyStatusAsync(CancellationToken cancellationToken) => Task.FromResult<AiKeyStatus?>(null);
    }

    private static AiUsageCall Row(string generation, AiCostStatus status, decimal? cost, AiProviderKind provider = AiProviderKind.OpenRouter,
        long? inputTokens = null) => new()
    {
        Id = Guid.NewGuid(), OperationKind = AiOperationKind.Direct, OperationId = Guid.NewGuid(), ContractVersion = "v",
        Specialist = AiSpecialist.ReceiptExtractor, Provider = provider, RequestedModel = "acme/vision-model",
        ExternalGenerationId = generation, CostUsd = cost, CostStatus = status, ProviderOutcome = AiProviderOutcome.Succeeded,
        InputTokens = inputTokens, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2), MeteredAt = DateTimeOffset.UtcNow.AddMinutes(-1)
    };

    private async Task<AiUsageCall> LoadAsync(Guid id)
    {
        await using var scope = db.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiUsageCall>().AsNoTracking().SingleAsync(row => row.Id == id);
    }

    [PostgresFact]
    public async Task Unknown_rows_are_reconciled_reported_rows_are_never_overwritten_and_a_difference_is_recorded()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var unknown = Row($"gen-a-{tag}", AiCostStatus.Unknown, null);
        var partial = Row($"gen-g-{tag}", AiCostStatus.Unknown, null, inputTokens: 11);
        var same = Row($"gen-b-{tag}", AiCostStatus.Reported, 0.001m);
        var different = Row($"gen-c-{tag}", AiCostStatus.Reported, 0.002m);
        var missing = Row($"gen-d-{tag}", AiCostStatus.Unknown, null);
        var fake = Row($"gen-e-{tag}", AiCostStatus.NotApplicable, null, AiProviderKind.Fake);
        await using (var scope = db.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            context.AddRange(unknown, partial, same, different, missing, fake);
            await context.SaveChangesAsync();
        }
        var lookup = new ScriptedLookup(id => id switch
        {
            _ when id == unknown.ExternalGenerationId => Found(0.003m, 100, 20, 5, 10, "acme/vision-model", "UpstreamCo"),
            _ when id == partial.ExternalGenerationId => Found(0.004m, 99, 9, null, null, null, null),
            _ when id == same.ExternalGenerationId => Found(0.001m),
            _ when id == different.ExternalGenerationId => Found(0.0025m),
            _ when id == missing.ExternalGenerationId => AiGenerationLookupResult.NotFound,
            _ => throw new InvalidOperationException("Unexpected lookup.")
        });

        var summary = await db.Recorder().ReconcileCostsAsync(lookup, 50, TimeSpan.Zero, TimeSpan.FromMinutes(10), default);

        Assert.Equal((5, 2, 1, 1, 1, 0), (summary.Examined, summary.Filled, summary.Confirmed, summary.Mismatched, summary.NotFound, summary.Unavailable));
        Assert.DoesNotContain(fake.ExternalGenerationId!, lookup.Asked);

        var filled = await LoadAsync(unknown.Id);
        Assert.Equal((0.003m, 0.003m, AiCostStatus.Reconciled), (filled.CostUsd, filled.ReconciledCostUsd, filled.CostStatus));
        Assert.Equal((100L, 20L, 5L, 10L, "acme/vision-model", "UpstreamCo"),
            (filled.InputTokens, filled.OutputTokens, filled.ReasoningTokens, filled.CachedTokens, filled.ActualModel, filled.UpstreamProvider));
        // The visible share is derived in the same update (output 20 - reasoning 5); without a reasoning figure it stays unknown.
        Assert.Equal((15L, false), (filled.VisibleOutputTokens, filled.VisibleOutputMeasured));
        Assert.Null((await LoadAsync(partial.Id)).VisibleOutputTokens);
        // Existing metering is never replaced by the lookup.
        Assert.Equal((11L, 9L, 0.004m), ((await LoadAsync(partial.Id)).InputTokens, (await LoadAsync(partial.Id)).OutputTokens, (await LoadAsync(partial.Id)).CostUsd));
        var confirmed = await LoadAsync(same.Id);
        Assert.Equal((0.001m, 0.001m, AiCostStatus.Reported), (confirmed.CostUsd, confirmed.ReconciledCostUsd, confirmed.CostStatus));
        var kept = await LoadAsync(different.Id);
        Assert.Equal((0.002m, 0.0025m, AiCostStatus.Reported), (kept.CostUsd, kept.ReconciledCostUsd, kept.CostStatus));
        var absent = await LoadAsync(missing.Id);
        Assert.Equal((null, AiCostStatus.Unknown), (absent.CostUsd, absent.CostStatus));
        Assert.NotNull(absent.ReconcileCheckedAt);
        Assert.Null((await LoadAsync(fake.Id)).ReconciledCostUsd);

        // Finished rows are not asked again, a not-found one waits for the recheck delay (and is retried on demand).
        var again = new ScriptedLookup(_ => AiGenerationLookupResult.NotFound);
        var quiet = await db.Recorder().ReconcileCostsAsync(again, 50, TimeSpan.Zero, TimeSpan.FromMinutes(10), default);
        Assert.Equal(0, quiet.Examined);
        var forced = await db.Recorder().ReconcileCostsAsync(again, 50, TimeSpan.Zero, TimeSpan.Zero, default);
        Assert.Contains(missing.ExternalGenerationId!, again.Asked);
        Assert.True(forced.NotFound >= 1);
    }

    [PostgresFact]
    public async Task A_provider_outage_stops_the_batch_after_three_failures_and_changes_no_cost()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var rows = Enumerable.Range(0, 5).Select(index => Row($"gen-out-{index}-{tag}", AiCostStatus.Unknown, null)).ToArray();
        await using (var scope = db.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            context.AddRange(rows);
            await context.SaveChangesAsync();
        }
        var lookup = new ScriptedLookup(_ => AiGenerationLookupResult.Unavailable);

        var summary = await db.Recorder().ReconcileCostsAsync(lookup, 5, TimeSpan.Zero, TimeSpan.FromMinutes(10), default);

        Assert.Equal((5, 3, 0), (summary.Examined, summary.Unavailable, summary.Filled));
        Assert.Equal(3, lookup.Asked.Count);
        foreach (var row in rows) Assert.Null((await LoadAsync(row.Id)).CostUsd);
    }

    private static AiGenerationLookupResult Found(decimal cost, long? input = null, long? output = null, long? reasoning = null,
        long? cached = null, string? model = null, string? upstream = null)
        => new(AiLookupStatus.Found, new AiGenerationDetails(cost, null, input, output, reasoning, cached, model, upstream));
}

public sealed class OpenRouterProbeTests(UsageDatabase db) : IClassFixture<UsageDatabase>
{
    private static readonly (string, string?)[] Cloud = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real")];

    private static string Chat(string model, string content, decimal cost, string generation) => $$$"""
        {"id":"{{{generation}}}","model":"{{{model}}}","provider":"UpstreamCo","choices":[{"finish_reason":"stop",
         "message":{"role":"assistant","content":{{{JsonSerializer.Serialize(content)}}}}}],
         "usage":{"prompt_tokens":50,"completion_tokens":8,"total_tokens":58,"cost":{{{cost.ToString(CultureInfo.InvariantCulture)}}}}}
        """;

    private sealed class Rig
    {
        public OpenRouterTests.StubHandler Chat { get; }
        public OpenRouterTests.ManualClock Clock { get; } = new();
        public AiModelProbe Probe { get; }

        public Rig(UsageDatabase db, Func<HttpRequestMessage, HttpResponseMessage> chat)
        {
            Chat = new OpenRouterTests.StubHandler(chat);
            var catalogHandler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson));
            var catalog = new OpenRouterCatalog(new HttpClient(catalogHandler), "k-not-real", Clock);
            var provider = new OpenRouterProvider(new HttpClient(Chat), "k-not-real", catalog.SupportsTemperature);
            var router = new AiProviderRouter(OpenRouterTests.Deployment(Cloud), new FakeAiProvider(), provider, catalog);
            var store = new AiConfigurationStore(null!, router, Clock);
            Probe = new AiModelProbe(store, router, db.Recorder(), Clock, new AiProbeThrottle(), NullLogger<AiModelProbe>.Instance);
        }
    }

    private async Task<AiUsageCall[]> ProbeRowsAsync(string model)
    {
        await using var scope = db.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiUsageCall>().AsNoTracking()
            .Where(row => row.OperationKind == AiOperationKind.Probe && row.RequestedModel == model).OrderBy(row => row.StartedAt).ToArrayAsync();
    }

    [PostgresFact]
    public async Task Vision_probe_sends_one_synthetic_image_with_the_production_request_policy_and_records_the_cost()
    {
        var generation = "gen-probe-vision-" + Guid.NewGuid().ToString("N");
        var rig = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.OK,
            Chat("acme/vision-model", """{"ok":true,"color":"red"}""", 0.0004m, generation)));

        var result = await rig.Probe.RunAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model", default);

        Assert.True(result.Passed);
        Assert.Null(result.FailureCode);
        Assert.All(result.Checks, check => Assert.True(check.Passed, check.Name));
        Assert.Contains(result.Checks, check => check.Name == "image_understood");
        Assert.Equal(("acme/vision-model", 0.0004m, generation), (result.ActualModel, result.CostUsd, result.GenerationId));
        var sent = Assert.Single(rig.Chat.Requests);
        using var body = JsonDocument.Parse(sent.Body);
        Assert.Equal("acme/vision-model", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(512, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Contains("data:image/png;base64,", sent.Body, StringComparison.Ordinal);
        // The catalog entry declares no structured_outputs: same json_object choice as a saved selection would pin.
        Assert.Equal("json_object", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        var policy = body.RootElement.GetProperty("provider");
        Assert.False(policy.GetProperty("allow_fallbacks").GetBoolean());
        Assert.True(policy.GetProperty("zdr").GetBoolean());
        Assert.DoesNotContain("k-not-real", sent.Body, StringComparison.Ordinal);

        var row = Assert.Single(await ProbeRowsAsync("acme/vision-model"), item => item.ExternalGenerationId == generation);
        Assert.Equal((AiCostStatus.Reported, AiProviderOutcome.Succeeded, "Validated", 0.0004m, AiSpecialist.NutritionExtractor),
            (row.CostStatus, row.ProviderOutcome, row.ValidationOutcome, row.CostUsd, row.Specialist));
        Assert.Equal(AiModelProbe.ContractVersion, row.ContractVersion);
    }

    [PostgresFact]
    public async Task Text_probe_announces_the_schema_to_models_that_support_it_and_sends_no_image()
    {
        var rig = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.OK,
            Chat("acme/text-model", """{"ok":true,"word":"Basket"}""", 0m, "gen-probe-text-" + Guid.NewGuid().ToString("N"))));

        var result = await rig.Probe.RunAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/text-model:free", default);

        Assert.True(result.Passed);
        Assert.Equal(0m, result.CostUsd);
        var sent = Assert.Single(rig.Chat.Requests);
        Assert.DoesNotContain("image_url", sent.Body, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(sent.Body);
        var format = body.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    [PostgresFact]
    public async Task Wrong_answer_and_provider_rejection_fail_the_probe_without_retry_or_fallback_but_stay_in_the_ledger()
    {
        var wrong = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.OK,
            Chat("acme/vision-model", """{"ok":true,"color":"blue"}""", 0.0004m, "gen-probe-wrong-" + Guid.NewGuid().ToString("N"))));
        var notSeen = await wrong.Probe.RunAsync(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "acme/vision-model", default);
        Assert.False(notSeen.Passed);
        Assert.Equal("WrongAnswer", notSeen.FailureCode);
        Assert.Contains(notSeen.Checks, check => check is { Name: "image_understood", Passed: false });
        Assert.Contains(notSeen.Checks, check => check is { Name: "valid_json", Passed: true });
        Assert.Single(wrong.Chat.Requests);

        var malformed = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.OK,
            Chat("acme/vision-model", "I see a red square.", 0.0004m, "gen-probe-prose-" + Guid.NewGuid().ToString("N"))));
        var prose = await malformed.Probe.RunAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model", default);
        Assert.Equal("MalformedOutput", prose.FailureCode);

        var rejecting = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"no endpoint supports response_format"}}"""));
        var refused = await rejecting.Probe.RunAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model", default);
        Assert.False(refused.Passed);
        Assert.Equal("Unavailable", refused.FailureCode);
        Assert.False(refused.Checks.Single(check => check.Name == "provider_accepted_request").Passed);
        Assert.Single(rejecting.Chat.Requests);
        Assert.Null(refused.CostUsd);

        var rows = await ProbeRowsAsync("acme/vision-model");
        Assert.Contains(rows, row => row.ProviderOutcome == AiProviderOutcome.Failed && row.CostStatus == AiCostStatus.Unknown);
        Assert.Contains(rows, row => row.ValidationOutcome == nameof(AiFailureCode.InvalidSchema) && row.CostStatus == AiCostStatus.Reported);
    }

    [PostgresFact]
    public async Task Probe_refuses_unsupported_providers_incompatible_models_and_bursts_before_any_call()
    {
        var rig = new Rig(db, _ => OpenRouterTests.Json(HttpStatusCode.OK,
            Chat("acme/vision-model", """{"ok":true,"color":"red"}""", 0.0004m, "gen-probe-burst-" + Guid.NewGuid().ToString("N"))));

        async Task<string> CodeAsync(AiSpecialist specialist, AiProviderKind provider, string model)
            => (await Assert.ThrowsAsync<AiConfigurationException>(() => rig.Probe.RunAsync(specialist, provider, model, default))).Code;
        Assert.Equal("probe_provider_unsupported", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.Fake, "fake-text-v1"));
        Assert.Equal("probe_provider_unsupported", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.Sparky, "local"));
        // A text-only model cannot serve a vision specialist: refused before the paid call, like saving the selection.
        Assert.Equal("model_incompatible", await CodeAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/text-model:free"));
        Assert.Equal("model_unavailable", await CodeAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/not-listed"));
        Assert.Equal("model_incompatible", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "bad model!"));
        Assert.Empty(rig.Chat.Requests);

        Assert.True((await rig.Probe.RunAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model", default)).Passed);
        Assert.Equal("probe_rate_limited", await CodeAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model"));
        Assert.Single(rig.Chat.Requests);
        rig.Clock.Advance(AiModelProbe.MinInterval + TimeSpan.FromSeconds(1));
        Assert.True((await rig.Probe.RunAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/vision-model", default)).Passed);
        Assert.Equal(2, rig.Chat.Requests.Count);
    }
}
