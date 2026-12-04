using System.Net;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// OR11 / ADR-35: the data-retention policy of OpenRouter (protected = data_collection deny + zdr true, permissive = allow + false).
/// Synthetic fixtures only: stub handlers, nothing reaches the network.
/// </summary>
public sealed class OpenRouterDataModeTests
{
    private static readonly (string, string?)[] Cloud = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "deploy-key-not-real")];

    private static AiRequest Request(string model = "acme/text-model", long? settingsVersion = null)
    {
        var pin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, model, model, true,
            AiContracts.VersionFor(AiSpecialist.ProductResolver));
        return new AiRequest(pin, Guid.NewGuid(), "INSTRUCTIONS", JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone(),
            new AiInput("hello", []), 1234, settingsVersion);
    }

    private static JsonElement ProviderBlock(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("provider").Clone();
    }

    private static OpenRouterProvider Provider(Func<AiProviderConnection?> connection, OpenRouterTests.StubHandler handler)
        => new(new HttpClient(handler), connection);

    private static OpenRouterModel Model(string id, params string[] parameters)
        => new(id, id, ["text"], ["text"], parameters, 32000, 4096, new OpenRouterPricing(0, 0, null, null, null), null);

    // ---------------------------------------------------------------- the request body

    [Fact]
    public void The_body_carries_deny_and_zdr_by_default_and_allow_and_no_zdr_in_the_permissive_mode_and_never_relaxes_routing()
    {
        var provider = Provider(() => null, new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}")));

        foreach (var (mode, collection, zdr) in new[] { (AiDataMode.Protected, "deny", true), (AiDataMode.Permissive, "allow", false) })
        {
            var block = ProviderBlock(provider.BuildBody(Request(), mode).ToJsonString());
            Assert.Equal(collection, block.GetProperty("data_collection").GetString());
            Assert.Equal(zdr, block.GetProperty("zdr").GetBoolean());
            // Both modes: same-model endpoints only, parameters honoured, no fallback.
            Assert.False(block.GetProperty("allow_fallbacks").GetBoolean());
            Assert.True(block.GetProperty("require_parameters").GetBoolean());
            Assert.Equal("price", block.GetProperty("sort").GetString());
            Assert.Equal(5, block.EnumerateObject().Count());
        }
        // The default of the argument is the protected policy.
        var fallback = ProviderBlock(provider.BuildBody(Request()).ToJsonString());
        Assert.Equal(("deny", true), (fallback.GetProperty("data_collection").GetString(), fallback.GetProperty("zdr").GetBoolean()));
    }

    [Fact]
    public async Task The_provider_sends_the_policy_of_the_connection_it_uses_and_stamps_it_on_every_dispatched_result()
    {
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-not-real", 1, 5, AiDataMode.Permissive);
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, AiProviderSettingsTests.ChatReply));
        var provider = Provider(() => connection, handler);

        var allowed = await provider.InvokeAsync(Request(), default);
        Assert.Null(allowed.Failure);
        Assert.Equal("permissive", allowed.Usage!.DataPolicy);
        var sent = ProviderBlock(handler.Requests.Single().Body);
        Assert.Equal(("allow", false), (sent.GetProperty("data_collection").GetString(), sent.GetProperty("zdr").GetBoolean()));

        // The next call picks up the new connection (the panel applies a change without a restart).
        connection = new("https://openrouter.ai/api/v1", "key-not-real", 2, 6, AiDataMode.Protected);
        var denied = await provider.InvokeAsync(Request(), default);
        Assert.Equal("protected", denied.Usage!.DataPolicy);
        sent = ProviderBlock(handler.Requests[1].Body);
        Assert.Equal(("deny", true), (sent.GetProperty("data_collection").GetString(), sent.GetProperty("zdr").GetBoolean()));

        // A refusal by the provider and a transport error were dispatched with the policy too.
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.NotFound,
            """{"error":{"code":404,"message":"No endpoints found matching your data policy"}}""");
        var refused = await provider.InvokeAsync(Request(), default);
        Assert.Equal((AiFailureCode.NoCompliantEndpoint, "protected"), (refused.Failure?.Code, refused.Usage?.DataPolicy));
        handler.Respond = _ => throw new HttpRequestException("down");
        var transport = await provider.InvokeAsync(Request(), default);
        Assert.Equal((AiFailureCode.Unavailable, "protected"), (transport.Failure?.Code, transport.Usage?.DataPolicy));
    }

    [Fact]
    public async Task A_call_that_is_never_sent_records_no_policy()
    {
        AiProviderConnection? connection = null;
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, AiProviderSettingsTests.ChatReply));
        var provider = Provider(() => connection, handler);

        var notConfigured = await provider.InvokeAsync(Request(), default);
        Assert.Equal(AiFailureCode.Unavailable, notConfigured.Failure?.Code);
        Assert.Null(notConfigured.Usage);

        // The job was pinned with the settings version that carried the other policy: refused before anything is built.
        connection = new("https://openrouter.ai/api/v1", "key-not-real", 1, 5, AiDataMode.Permissive);
        var stale = await provider.InvokeAsync(Request(settingsVersion: 4), default);
        Assert.Equal((AiFailureCode.Unavailable, AiHarness.SettingsChangedDetail), (stale.Failure?.Code, stale.Failure?.Detail));
        Assert.Null(stale.Usage);
        Assert.Empty(handler.Requests);
    }

    // ---------------------------------------------------------------- effective settings

    [Fact]
    public void The_mode_comes_only_from_a_live_override_of_openrouter_and_anything_else_is_protected()
    {
        var settings = AiProviderSettingsTests.Settings(Cloud);
        var none = settings.Get(AiProviderKind.OpenRouter);
        Assert.Equal((AiDataMode.Protected, AiSettingsSource.Deployment), (none.DataMode, none.Source));
        Assert.Equal(AiDataMode.Protected, settings.Connection(AiProviderKind.OpenRouter)!.DataMode);

        AiProviderSettingsRow Permissive(bool overridden = true, string mode = AiDataModes.PermissiveName)
        {
            var row = AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 3, overridden);
            row.DataMode = mode;
            return row;
        }

        settings.Apply([Permissive()]);
        Assert.Equal(AiDataMode.Permissive, settings.Get(AiProviderKind.OpenRouter).DataMode);
        Assert.Equal(AiDataMode.Permissive, settings.Connection(AiProviderKind.OpenRouter)!.DataMode);

        // A reset tombstone keeps the row but the deployment applies again, and the deployment knows no permissive mode.
        settings.Apply([Permissive(overridden: false)]);
        Assert.Equal(AiDataMode.Protected, settings.Get(AiProviderKind.OpenRouter).DataMode);
        Assert.Equal(AiDataMode.Protected, settings.Connection(AiProviderKind.OpenRouter)!.DataMode);

        // An unknown stored value is never read as permissive.
        foreach (var odd in new[] { "", "Permissive", "allow", "garbage" })
        {
            settings.Apply([Permissive(mode: odd)]);
            Assert.Equal(AiDataMode.Protected, settings.Get(AiProviderKind.OpenRouter).DataMode);
        }

        // Sparky has no data policy: a stored value is ignored.
        var sparky = AiProviderSettingsTests.Settings([.. AiProviderSettingsTests.SparkyBase, .. Cloud]);
        var sparkyRow = AiProviderSettingsTests.Row(AiProviderKind.Sparky, 2, url: "https://llama.lan/v1");
        sparkyRow.DataMode = AiDataModes.PermissiveName;
        sparky.Apply([sparkyRow]);
        Assert.Equal(AiDataMode.Protected, sparky.Get(AiProviderKind.Sparky).DataMode);
        Assert.Equal(AiDataMode.Protected, sparky.Connection(AiProviderKind.Sparky)!.DataMode);
    }

    [Fact]
    public void The_mode_names_are_stable_and_parsed_strictly()
    {
        Assert.Equal(("protected", "permissive"), (AiDataModes.Name(AiDataMode.Protected), AiDataModes.Name(AiDataMode.Permissive)));
        Assert.Equal(("deny", "allow"), (AiDataModes.DataCollection(AiDataMode.Protected), AiDataModes.DataCollection(AiDataMode.Permissive)));
        Assert.Equal((true, false), (AiDataModes.Zdr(AiDataMode.Protected), AiDataModes.Zdr(AiDataMode.Permissive)));
        Assert.True(AiDataModes.TryParse("permissive", out var parsed) && parsed == AiDataMode.Permissive);
        Assert.True(AiDataModes.TryParse("protected", out parsed) && parsed == AiDataMode.Protected);
        Assert.False(AiDataModes.TryParse(null, out parsed));
        Assert.False(AiDataModes.TryParse("Permissive", out parsed));
        Assert.Equal(AiDataMode.Protected, parsed);
    }

    // ---------------------------------------------------------------- the advisory of the panel

    [Fact]
    public void The_zdr_advisory_follows_the_mode_and_a_free_model_is_no_longer_flagged_when_permissive()
    {
        var zdr = OpenRouterCatalog.ParseZdr("""
            {"data":[{"model_id":"acme/text-model","pricing":{"prompt":"0.000001","completion":"0.000002"},
                      "supported_parameters":["temperature","response_format","structured_outputs"]}]}
            """u8.ToArray());
        string[] parameters = ["temperature", "response_format", "structured_outputs"];
        var free = Model("acme/text-model:free", parameters);
        var paid = Model("acme/text-model", parameters);

        // Protected (default, unchanged): the free variant has no ZDR endpoint, the paid one does.
        Assert.Equal(AiDataPolicyStatus.NoCompliantEndpoint, OpenRouterDataPolicy.Evaluate(free, zdr).Status);
        Assert.Equal(AiDataPolicyStatus.NoCompliantEndpoint, OpenRouterDataPolicy.Evaluate(free, zdr, AiDataMode.Protected).Status);
        Assert.Equal(AiDataPolicyStatus.Compliant, OpenRouterDataPolicy.Evaluate(paid, zdr, AiDataMode.Protected).Status);

        // Permissive: the ZDR list proves nothing, so neither model is flagged, with or without the list.
        foreach (var list in new[] { zdr, null })
        {
            foreach (var model in new[] { free, paid })
            {
                var advisory = OpenRouterDataPolicy.Evaluate(model, list, AiDataMode.Permissive);
                Assert.Equal((AiDataPolicyStatus.Unknown, "data_policy_permissive"), (advisory.Status, advisory.Reason));
            }
        }
    }

    [Fact]
    public async Task The_listing_does_not_fetch_the_zdr_list_in_the_permissive_mode_and_flags_the_free_model_in_the_protected_one()
    {
        var clock = new OpenRouterTests.ManualClock();
        var handler = new OpenRouterTests.StubHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal)
            ? OpenRouterTests.Json(HttpStatusCode.OK, """{"data":[{"model_id":"acme/text-model","pricing":{"prompt":"0.000001","completion":"0.000002"},"supported_parameters":["temperature","response_format","structured_outputs"]}]}""")
            : OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson));
        var deployment = OpenRouterTests.Deployment(Cloud);
        var settings = new AiProviderSettings(deployment, null, AiProviderSettingsTests.Protector());
        var catalog = new OpenRouterCatalog(new HttpClient(handler), () => settings.Connection(AiProviderKind.OpenRouter), clock);
        var provider = new OpenRouterProvider(new HttpClient(handler), () => settings.Connection(AiProviderKind.OpenRouter));
        var router = new AiProviderRouter(deployment, new FakeAiProvider(), provider, catalog, settings);
        var store = new AiConfigurationStore(null!, router, clock);

        async Task<AiModelEntry> FreeModel()
            => (await store.DiscoverAsync(AiProviderKind.OpenRouter, default)).Single(entry => entry.Model == "acme/text-model:free");

        Assert.Equal(AiDataPolicyStatus.NoCompliantEndpoint, (await FreeModel()).DataPolicy!.Status);
        Assert.Contains(handler.Requests, request => request.Uri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal));

        var row = AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 1);
        row.DataMode = AiDataModes.PermissiveName;
        row.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
        settings.Apply([row]);
        handler.Requests.Clear();
        catalog.Reset();
        var permissive = await FreeModel();
        Assert.Equal((AiDataPolicyStatus.Unknown, "data_policy_permissive"), (permissive.DataPolicy!.Status, permissive.DataPolicy.Reason));
        Assert.DoesNotContain(handler.Requests, request => request.Uri!.AbsolutePath.EndsWith("/endpoints/zdr", StringComparison.Ordinal));
    }
}
