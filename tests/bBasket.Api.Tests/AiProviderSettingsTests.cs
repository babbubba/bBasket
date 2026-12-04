using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using System.Net.Sockets;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Admin-panel provider settings (ADR-34): precedence, protection of the key, URL rules, transports, tester, version fence.</summary>
public sealed class AiProviderSettingsTests
{
    private const string FakeKey = "sk-or-test-key-not-real";
    private static readonly (string, string?)[] Cloud = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "deploy-key-not-real")];
    internal static readonly (string, string?)[] SparkyBase =
    [
        ("Ai:Mode", "Sparky"), ("Ai:Sparky:BaseUrl", "https://sparky.example.test/v1"),
        ("Ai:Sparky:Models:0:Alias", "local"), ("Ai:Sparky:Models:0:Id", "local"), ("Ai:Sparky:Models:0:Specialists:0", "ProductResolver")
    ];
    private static readonly (string, string?)[] SparkyKeyed = [.. SparkyBase, ("Ai:Sparky:ApiKey", "sparky-key-not-real")];

    internal static AiProviderKeyProtector Protector() => new(new EphemeralDataProtectionProvider());

    internal static AiProviderSettings Settings(params (string, string?)[] configuration)
        => new(OpenRouterTests.Deployment(configuration), null, Protector());

    internal static AiProviderSettingsRow Row(AiProviderKind kind, long version, bool overridden = true, string? url = null, bool enabled = true,
        string mode = AiProviderSettingsRow.KeyDeployment, string? cipher = null)
        => new()
        {
            Provider = kind.ToString(), Overridden = overridden, BaseUrl = overridden ? url ?? AiProviderUrl.OpenRouterDefault : null,
            Enabled = overridden && enabled, ApiKeyMode = mode, ApiKeyProtected = cipher, Version = version, UpdatedBy = Guid.NewGuid(),
            UpdatedAt = DateTimeOffset.UtcNow
        };

    // ---------------------------------------------------------------- pre-existing configurations (regression)

    [Fact]
    public void Fake_only_install_has_no_cloud_and_no_sparky_and_is_unchanged_by_an_empty_settings_table()
    {
        var settings = Settings();
        foreach (var round in new[] { 0, 1 })
        {
            if (round == 1) settings.Apply([]);
            Assert.True(settings.IsAvailable(AiProviderKind.Fake));
            var openRouter = settings.Get(AiProviderKind.OpenRouter);
            Assert.False(openRouter.Enabled);
            Assert.Equal((AiSettingsSource.Default, AiProviderUrl.OpenRouterDefault), (openRouter.Source, openRouter.BaseUrl));
            Assert.Null(settings.Connection(AiProviderKind.OpenRouter));
            Assert.False(settings.Get(AiProviderKind.Sparky).Applicable);
            Assert.Null(settings.Connection(AiProviderKind.Sparky));
            Assert.Equal(0, settings.Version(AiProviderKind.OpenRouter));
        }
    }

    [Fact]
    public void Sparky_only_from_the_deployment_keeps_its_endpoint_and_key_and_runs_without_a_key_when_none_is_configured()
    {
        var keyed = Settings(SparkyKeyed);
        var connection = keyed.Connection(AiProviderKind.Sparky)!;
        Assert.Equal(("https://sparky.example.test/v1", "sparky-key-not-real"), (connection.BaseUrl, connection.ApiKey));
        var effective = keyed.Get(AiProviderKind.Sparky);
        Assert.Equal((AiSettingsSource.Deployment, AiSettingsSource.Deployment, AiKeySource.Deployment),
            (effective.Source, effective.UrlSource, effective.KeySource));
        Assert.False(keyed.IsAvailable(AiProviderKind.OpenRouter));

        var keyless = Settings(SparkyBase);
        var open = keyless.Connection(AiProviderKind.Sparky)!;
        Assert.Equal("https://sparky.example.test/v1", open.BaseUrl);
        Assert.Null(open.ApiKey);
        Assert.True(keyless.Get(AiProviderKind.Sparky).Configured);
    }

    [Fact]
    public void Sparky_without_an_endpoint_starts_and_is_not_configured_until_the_panel_provides_it()
    {
        var settings = Settings(("Ai:Mode", "Sparky"), ("Ai:Sparky:Models:0:Alias", "local"), ("Ai:Sparky:Models:0:Id", "local"),
            ("Ai:Sparky:Models:0:Specialists:0", "ProductResolver"));
        Assert.True(settings.Get(AiProviderKind.Sparky).Applicable);
        Assert.False(settings.IsAvailable(AiProviderKind.Sparky));
        Assert.Null(settings.Connection(AiProviderKind.Sparky));
        settings.Apply([Row(AiProviderKind.Sparky, 1, url: "https://llama.lan:8443/v1", mode: AiProviderSettingsRow.KeyNone)]);
        var connection = settings.Connection(AiProviderKind.Sparky)!;
        Assert.Equal(("https://llama.lan:8443/v1", null), (connection.BaseUrl, connection.ApiKey));
    }

    [Fact]
    public void Sparky_plus_openrouter_and_openrouter_from_the_deployment_report_where_each_value_comes_from()
    {
        var both = Settings([.. SparkyKeyed, .. Cloud]);
        Assert.True(both.IsAvailable(AiProviderKind.Sparky) && both.IsAvailable(AiProviderKind.OpenRouter));
        var openRouter = both.Get(AiProviderKind.OpenRouter);
        Assert.Equal((AiSettingsSource.Deployment, AiSettingsSource.Default, AiSettingsSource.Deployment, AiKeySource.Deployment),
            (openRouter.Source, openRouter.UrlSource, openRouter.EnabledSource, openRouter.KeySource));
        var connection = both.Connection(AiProviderKind.OpenRouter)!;
        Assert.Equal((AiProviderUrl.OpenRouterDefault, "deploy-key-not-real"), (connection.BaseUrl, connection.ApiKey));

        var cloudOnly = Settings(Cloud);
        Assert.True(cloudOnly.IsAvailable(AiProviderKind.OpenRouter));
        Assert.True(cloudOnly.IsAvailable(AiProviderKind.Fake));
        Assert.False(cloudOnly.IsAvailable(AiProviderKind.Sparky));
    }

    [Fact]
    public void Openrouter_enabled_without_a_key_starts_and_is_not_configured_with_no_fallback()
    {
        var settings = Settings(("Ai:OpenRouter:Enabled", "true"));
        var effective = settings.Get(AiProviderKind.OpenRouter);
        Assert.True(effective.Enabled);
        Assert.False(effective.Configured);
        Assert.False(settings.IsAvailable(AiProviderKind.OpenRouter));
        Assert.Null(settings.Connection(AiProviderKind.OpenRouter));
        Assert.True(Settings(("Ai:Mode", "OpenRouter")).Get(AiProviderKind.OpenRouter).Enabled);
    }

    [Fact]
    public void An_unreadable_database_treats_the_configurable_providers_as_not_configured_and_only_a_missing_table_uses_the_deployment()
    {
        var deployment = OpenRouterTests.Deployment([.. SparkyKeyed, .. Cloud]);
        // An override (switched off, another URL or key) may exist and cannot be seen: nothing falls back to the deployment values.
        foreach (var failure in new Exception[]
                 {
                     new InvalidOperationException("database unavailable"),
                     new PostgresException("terminating connection", "FATAL", "FATAL", "57P01"),
                     new InvalidOperationException("wrapped", new PostgresException("permission denied", "ERROR", "ERROR", "42501"))
                 })
        {
            var settings = new AiProviderSettings(deployment, new ThrowingScopes(failure), Protector());
            foreach (var kind in new[] { AiProviderKind.OpenRouter, AiProviderKind.Sparky })
            {
                Assert.False(settings.Get(kind).Configured);
                Assert.False(settings.IsAvailable(kind));
                Assert.Null(settings.Connection(kind));
            }
        }

        // Table not created yet (before the migration ran): there cannot be an override, the deployment is the whole truth.
        var missing = new AiProviderSettings(deployment, new ThrowingScopes(new InvalidOperationException("wrapped",
            new PostgresException("relation \"processing.ai_provider_settings\" does not exist", "ERROR", "ERROR", "42P01"))), Protector());
        Assert.True(missing.IsAvailable(AiProviderKind.OpenRouter));
        Assert.True(missing.IsAvailable(AiProviderKind.Sparky));
        Assert.Equal(0, missing.Version(AiProviderKind.OpenRouter));
    }

    private sealed class ThrowingScopes(Exception failure) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw failure;
    }

    // ---------------------------------------------------------------- precedence, runtime reload

    [Fact]
    public void The_database_value_wins_and_a_reset_returns_to_the_deployment_without_losing_the_version()
    {
        var protector = Protector();
        var settings = new AiProviderSettings(OpenRouterTests.Deployment([.. Cloud, ("Ai:OpenRouter:AllowedHosts:0", "proxy.example.test")]), null, protector);
        var changes = new List<AiProviderKind>();
        settings.Apply([]); // the first load notifies everybody; start counting after it
        settings.Changed += changes.Add;

        // Switched off in the panel although the deployment enables it.
        settings.Apply([Row(AiProviderKind.OpenRouter, 1, enabled: false)]);
        Assert.False(settings.IsAvailable(AiProviderKind.OpenRouter));
        Assert.Equal((AiSettingsSource.Database, AiSettingsSource.Database), (settings.Get(AiProviderKind.OpenRouter).EnabledSource, settings.Get(AiProviderKind.OpenRouter).Source));
        Assert.Equal([AiProviderKind.OpenRouter], changes);

        // Key stored in the database, on an allowlisted host.
        var cipher = protector.Protect(AiProviderKind.OpenRouter, FakeKey);
        settings.Apply([Row(AiProviderKind.OpenRouter, 2, url: "https://proxy.example.test/v1", mode: AiProviderSettingsRow.KeyDatabase, cipher: cipher)]);
        var connection = settings.Connection(AiProviderKind.OpenRouter)!;
        Assert.Equal(("https://proxy.example.test/v1", FakeKey), (connection.BaseUrl, connection.ApiKey));
        Assert.Equal(AiKeySource.Database, settings.Get(AiProviderKind.OpenRouter).KeySource);

        // No key on purpose, or the deployment key again.
        settings.Apply([Row(AiProviderKind.OpenRouter, 3, mode: AiProviderSettingsRow.KeyNone)]);
        Assert.False(settings.IsAvailable(AiProviderKind.OpenRouter));
        Assert.False(settings.Get(AiProviderKind.OpenRouter).Configured);
        settings.Apply([Row(AiProviderKind.OpenRouter, 4, mode: AiProviderSettingsRow.KeyDeployment)]);
        Assert.Equal("deploy-key-not-real", settings.Connection(AiProviderKind.OpenRouter)!.ApiKey);

        // A host that left the allowlist makes the stored URL unusable (never silently the default host).
        settings.Apply([Row(AiProviderKind.OpenRouter, 5, url: "https://gone.example.test/v1")]);
        Assert.False(settings.Get(AiProviderKind.OpenRouter).UrlAllowed);
        Assert.Null(settings.Connection(AiProviderKind.OpenRouter));

        // Reset: tombstone, deployment applies again, version preserved.
        settings.Apply([Row(AiProviderKind.OpenRouter, 6, overridden: false)]);
        var reset = settings.Get(AiProviderKind.OpenRouter);
        Assert.Equal((AiSettingsSource.Deployment, 6L, true), (reset.Source, reset.Version, settings.IsAvailable(AiProviderKind.OpenRouter)));
        Assert.Equal(6, changes.Count(kind => kind == AiProviderKind.OpenRouter));
        Assert.DoesNotContain(AiProviderKind.Sparky, changes);
    }

    [Fact]
    public void An_unreadable_stored_key_is_reported_and_never_replaced_by_the_deployment_key()
    {
        var settings = Settings(Cloud);
        var foreign = Protector().Protect(AiProviderKind.OpenRouter, FakeKey); // another key ring
        settings.Apply([Row(AiProviderKind.OpenRouter, 1, mode: AiProviderSettingsRow.KeyDatabase, cipher: foreign)]);
        var effective = settings.Get(AiProviderKind.OpenRouter);
        Assert.True(effective.KeyUnreadable);
        Assert.Null(effective.ApiKey);
        Assert.False(settings.IsAvailable(AiProviderKind.OpenRouter));
    }

    [Fact]
    public void Keys_are_encrypted_bound_to_the_provider_and_never_printed()
    {
        var protector = Protector();
        var cipher = protector.Protect(AiProviderKind.OpenRouter, FakeKey);
        Assert.DoesNotContain(FakeKey, cipher, StringComparison.Ordinal);
        Assert.Equal(FakeKey, protector.TryUnprotect(AiProviderKind.OpenRouter, cipher));
        Assert.Null(protector.TryUnprotect(AiProviderKind.Sparky, cipher));
        Assert.Null(protector.TryUnprotect(AiProviderKind.OpenRouter, "not-a-protected-payload"));

        var effective = Settings(Cloud).Get(AiProviderKind.OpenRouter);
        Assert.DoesNotContain("deploy-key", effective.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("deploy-key", new AiProviderConnection("https://x/v1", "deploy-key-not-real", 1).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(FakeKey, new AiProviderSettingsChange("https://x", true, AiApiKeyAction.Replace, FakeKey).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_saved_change_resets_what_was_learned_with_the_old_settings_and_applies_to_the_next_call()
    {
        var clock = new OpenRouterTests.ManualClock();
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-one-not-real", 1);
        var catalogHandler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson));
        var catalog = new OpenRouterCatalog(new HttpClient(catalogHandler), () => connection, clock);

        await catalog.GetAsync(default);
        await catalog.GetAsync(default);
        Assert.Single(catalogHandler.Requests);
        connection = new("https://proxy.example.test/v1", "key-two-not-real", 2);
        catalog.Reset();
        Assert.Null(catalog.Current);
        await catalog.GetAsync(default);
        Assert.Equal(2, catalogHandler.Requests.Count);
        Assert.Equal("https://proxy.example.test/v1/models", catalogHandler.Requests[1].Uri!.ToString());
        Assert.Equal("Bearer key-two-not-real", catalogHandler.Requests[1].Authorization);

        // Not configured: explicit error, no request.
        connection = null;
        catalog.Reset();
        var failure = await Assert.ThrowsAsync<OpenRouterCatalogException>(() => catalog.GetAsync(default));
        Assert.Equal("provider_not_configured", failure.Code);
        Assert.Equal(2, catalogHandler.Requests.Count);

        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, ChatReply));
        var provider = new OpenRouterProvider(new HttpClient(chat), () => connection);
        var refused = await provider.InvokeAsync(ProductRequest("acme/text-model"), default);
        Assert.Equal(AiFailureCode.Unavailable, refused.Failure?.Code);
        Assert.Empty(chat.Requests);
        connection = new("https://proxy.example.test/v1", "key-two-not-real", 3);
        Assert.Null((await provider.InvokeAsync(ProductRequest("acme/text-model"), default)).Failure);
        Assert.Equal("https://proxy.example.test/v1/chat/completions", chat.Requests.Single().Uri!.ToString());
        Assert.Equal("Bearer key-two-not-real", chat.Requests.Single().Authorization);

        var lookup = new OpenRouterGenerationLookup(new HttpClient(chat), () => connection);
        Assert.True(lookup.Available);
        connection = null;
        Assert.False(lookup.Available);
        Assert.Equal(AiLookupStatus.Unavailable, (await lookup.LookupAsync("gen-1", default)).Status);
        Assert.Single(chat.Requests);
    }

    internal const string ChatReply = """
        {"id":"gen-1","model":"acme/text-model","provider":"UpstreamCo","choices":[{"finish_reason":"stop",
         "message":{"role":"assistant","content":"{\"decisions\":[]}"}}],
         "usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12,"cost":0.0001}}
        """;

    internal static AiRequest ProductRequest(string model)
    {
        var pin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, model, model, true,
            AiContracts.VersionFor(AiSpecialist.ProductResolver));
        return new AiRequest(pin, Guid.NewGuid(), "INSTRUCTIONS", JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone(),
            new AiInput("hello", []), 1234);
    }

    // ---------------------------------------------------------------- Sparky without authentication

    [Fact]
    public async Task Sparky_without_a_key_sends_no_authorization_header_and_with_a_key_sends_it()
    {
        var seen = new List<string?>();
        var inner = new OpenRouterTests.StubHandler(request =>
        {
            seen.Add(request.Headers.Authorization?.ToString());
            return OpenRouterTests.Json(HttpStatusCode.OK, "{}");
        });
        using var client = new HttpClient(new NoPlaceholderAuthHandler(inner));
        using var keyless = new HttpRequestMessage(HttpMethod.Get, "https://sparky.example.test/v1/models");
        keyless.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AiDeployment.SparkyNoAuthPlaceholder);
        using var keyed = new HttpRequestMessage(HttpMethod.Get, "https://sparky.example.test/v1/models");
        keyed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sparky-key-not-real");
        (await client.SendAsync(keyless)).Dispose();
        (await client.SendAsync(keyed)).Dispose();
        Assert.Equal([null, "Bearer sparky-key-not-real"], seen);
    }

    // ---------------------------------------------------------------- URL rules and SSRF

    [Theory]
    [InlineData(AiProviderKind.OpenRouter, "https://openrouter.ai/api/v1", null)]
    [InlineData(AiProviderKind.OpenRouter, "https://openrouter.ai/api/v1/", null)]
    [InlineData(AiProviderKind.OpenRouter, "http://openrouter.ai/api/v1", "url_scheme_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "ftp://openrouter.ai/api/v1", "url_scheme_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://user:pw@openrouter.ai/api/v1", "url_credentials_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://openrouter.ai/api/v1?x=1", "url_query_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://openrouter.ai/api/v1#top", "url_query_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://evil.example.test/api/v1", "url_host_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://127.0.0.1/api/v1", "url_host_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://169.254.169.254/latest", "url_host_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://[::1]/v1", "url_host_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "https://10.0.0.5/v1", "url_host_not_allowed")]
    [InlineData(AiProviderKind.OpenRouter, "not a url", "invalid_url")]
    [InlineData(AiProviderKind.OpenRouter, "", "invalid_url")]
    [InlineData(AiProviderKind.Sparky, "http://llama.lan:8080/v1", null)]
    [InlineData(AiProviderKind.Sparky, "https://sparky.example.test/v1", null)]
    [InlineData(AiProviderKind.Sparky, "http://llama.lan:8080/api", "url_path_invalid")]
    [InlineData(AiProviderKind.Sparky, "http://llama.lan:8080/v1?x=1", "url_query_not_allowed")]
    [InlineData(AiProviderKind.Sparky, "file:///etc/passwd", "invalid_url")]
    [InlineData(AiProviderKind.Sparky, "ftp://llama.lan/v1", "url_scheme_not_allowed")]
    public void Provider_urls_are_validated_and_normalized(AiProviderKind kind, string value, string? expectedError)
    {
        var uri = AiProviderUrl.TryNormalize(kind, value, [], true, out var error);
        if (expectedError is null)
        {
            Assert.NotNull(uri);
            Assert.False(uri!.AbsoluteUri.EndsWith('/') && uri.AbsolutePath.Length > 1);
        }
        else
        {
            Assert.Null(uri);
            Assert.Equal(expectedError, error);
        }
    }

    [Fact]
    public void Urls_are_bounded_and_alternative_hosts_need_the_deployment_allowlist()
    {
        Assert.Equal("url_too_long", Error(AiProviderKind.OpenRouter, "https://openrouter.ai/" + new string('a', 200), []));
        Assert.Equal("url_host_not_allowed", Error(AiProviderKind.OpenRouter, "https://proxy.example.test/v1", []));
        Assert.NotNull(AiProviderUrl.TryNormalize(AiProviderKind.OpenRouter, "https://proxy.example.test/v1", ["proxy.example.test"], false, out _));
        // An allowlisted name never legitimizes a private address literal.
        Assert.Equal("url_host_not_allowed", Error(AiProviderKind.OpenRouter, "https://127.0.0.1/v1", ["127.0.0.1"]));
        // Sparky: with a list only the listed hosts are accepted.
        Assert.Equal("url_host_not_allowed", Error(AiProviderKind.Sparky, "http://other.lan/v1", ["llama.lan"]));
        Assert.NotNull(AiProviderUrl.TryNormalize(AiProviderKind.Sparky, "http://llama.lan/v1", ["llama.lan"], true, out _));
        static string Error(AiProviderKind kind, string url, string[] hosts)
        {
            Assert.Null(AiProviderUrl.TryNormalize(kind, url, hosts, true, out var error));
            return error;
        }
    }

    [Fact]
    public void Allowed_hosts_come_from_the_deployment_as_plain_host_names()
    {
        var indexed = OpenRouterTests.Deployment(("Ai:OpenRouter:AllowedHosts:0", "Proxy.Example.test"), ("Ai:OpenRouter:AllowedHosts:1", "llm.example.test"));
        Assert.Equal(["proxy.example.test", "llm.example.test"], indexed.OpenRouterAllowedHosts);
        Assert.Equal(["a.example.test", "b.example.test"],
            OpenRouterTests.Deployment(("Ai:OpenRouter:AllowedHosts", "a.example.test, b.example.test")).OpenRouterAllowedHosts);
        Assert.Throws<InvalidOperationException>(() => OpenRouterTests.Deployment(("Ai:OpenRouter:AllowedHosts:0", "https://proxy.example.test/v1")));
        Assert.Empty(OpenRouterTests.Deployment().OpenRouterAllowedHosts);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:192.168.0.1", false)]
    [InlineData("2a00:1450:4001:81b::200e", true)]
    [InlineData("64:ff9b::808:808", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("64:ff9b:1::1", false)]
    [InlineData("2002:808:808::1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("::7f00:1", false)]
    [InlineData("::808:808", false)]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("100::1", false)]
    public void Only_globally_routable_addresses_count_as_public(string address, bool expected)
        => Assert.Equal(expected, AiDeployment.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task Cloud_transports_refuse_non_public_addresses_when_connecting_and_never_follow_redirects_or_proxies()
    {
        using (var handler = AiProviderTransports.OpenRouterHandler())
        {
            Assert.False(handler.AllowAutoRedirect);
            Assert.False(handler.UseProxy);
            using var client = new HttpClient(handler);
            // The address is resolved and checked when the connection is made (DNS rebinding cannot swap it afterwards).
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://127.0.0.1:9/key"));
            Assert.Contains("public address", Chain(failure), StringComparison.Ordinal);
            var named = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://localhost:9/key"));
            Assert.Contains("public address", Chain(named), StringComparison.Ordinal);
        }
        using (var handler = AiProviderTransports.SparkyHandler())
        {
            Assert.False(handler.AllowAutoRedirect);
            Assert.False(handler.UseProxy);
            using var client = new HttpClient(handler);
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://8.8.8.8:9/v1/models"));
            Assert.Contains("private address", Chain(failure), StringComparison.Ordinal);
        }
        static string Chain(Exception exception)
            => string.Join(" | ", Enumerable.Range(0, 4).Aggregate((Exception?)exception, (current, _) => current?.InnerException) is null
                ? [exception.Message] : Walk(exception));
        static IEnumerable<string> Walk(Exception? exception)
        {
            for (; exception is not null; exception = exception.InnerException) yield return exception.Message;
        }
    }

    // ---------------------------------------------------------------- connection tester

    private static AiProviderConnectionTester Tester(AiProviderSettings settings, OpenRouterTests.StubHandler handler,
        OpenRouterTests.ManualClock? clock = null)
        => new(settings, _ => new HttpClient(handler), clock ?? new OpenRouterTests.ManualClock(), NullLogger<AiProviderConnectionTester>.Instance);

    [Fact]
    public async Task The_connection_test_is_a_free_get_with_outcome_and_latency_only_and_remembers_the_saved_result()
    {
        var clock = new OpenRouterTests.ManualClock();
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, """{"data":{"label":"SECRET-BODY"}}"""));
        var settings = Settings(Cloud);
        var tester = Tester(settings, handler, clock);

        var result = await tester.TestAsync(AiProviderKind.OpenRouter, null, null, default);

        Assert.True(result.Ok);
        Assert.Equal(("ok", 200), (result.Status, result.HttpStatus));
        var request = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Get, "https://openrouter.ai/api/v1/key", "Bearer deploy-key-not-real"),
            (request.Method, request.Uri!.ToString(), request.Authorization));
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("deploy-key", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-BODY", serialized, StringComparison.Ordinal);
        var remembered = settings.LastTest(AiProviderKind.OpenRouter)!;
        Assert.Equal((clock.GetUtcNow(), true, "ok"), (remembered.At, remembered.Ok, remembered.Status));

        // A change of the settings clears the remembered result.
        settings.Apply([Row(AiProviderKind.OpenRouter, 1)]);
        Assert.Null(settings.LastTest(AiProviderKind.OpenRouter));
    }

    [Theory]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "unauthorized")]
    [InlineData(429, "rate_limited")]
    [InlineData(302, "redirect_refused")]
    [InlineData(500, "http_error")]
    public async Task The_connection_test_maps_statuses_to_stable_outcomes(int status, string expected)
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json((HttpStatusCode)status, "{}"));
        var result = await Tester(Settings(Cloud), handler).TestAsync(AiProviderKind.OpenRouter, null, null, default);
        Assert.Equal((false, expected, status), (result.Ok, result.Status, result.HttpStatus));
    }

    [Fact]
    public async Task The_connection_test_reports_unreachable_and_timeout_without_details()
    {
        var down = new OpenRouterTests.StubHandler(_ => throw new HttpRequestException("connect failed to 10.0.0.1 with secret"));
        var unreachable = await Tester(Settings(Cloud), down).TestAsync(AiProviderKind.OpenRouter, null, null, default);
        Assert.Equal(("unreachable", null), (unreachable.Status, unreachable.HttpStatus));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(unreachable), StringComparison.Ordinal);

        var slow = new OpenRouterTests.StubHandler(_ => throw new TaskCanceledException("timeout"));
        Assert.Equal("timeout", (await Tester(Settings(Cloud), slow).TestAsync(AiProviderKind.OpenRouter, null, null, default)).Status);
    }

    [Fact]
    public async Task Sparky_is_tested_with_get_models_and_without_authorization_when_it_has_no_key()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}"));
        var tester = Tester(Settings(SparkyBase), handler);
        var result = await tester.TestAsync(AiProviderKind.Sparky, null, null, default);
        Assert.True(result.Ok);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://sparky.example.test/v1/models", request.Uri!.ToString());
        Assert.Null(request.Authorization);

        handler.Requests.Clear();
        await Tester(Settings(SparkyKeyed), handler).TestAsync(AiProviderKind.Sparky, null, null, default);
        Assert.Equal("Bearer sparky-key-not-real", handler.Requests.Single().Authorization);
    }

    [Fact]
    public async Task The_connection_test_without_what_it_needs_reports_not_configured_and_sends_nothing()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}"));
        var noKey = await Tester(Settings(("Ai:OpenRouter:Enabled", "true")), handler).TestAsync(AiProviderKind.OpenRouter, null, null, default);
        Assert.Equal(("not_configured", 0), (noKey.Status, noKey.LatencyMs));
        var noEndpoint = Settings(("Ai:Mode", "Sparky"), ("Ai:Sparky:Models:0:Alias", "l"), ("Ai:Sparky:Models:0:Id", "l"), ("Ai:Sparky:Models:0:Specialists:0", "ProductResolver"));
        Assert.Equal("not_configured", (await Tester(noEndpoint, handler).TestAsync(AiProviderKind.Sparky, null, null, default)).Status);
        Assert.Empty(handler.Requests);

        async Task<string?> CodeAsync(AiProviderKind kind, string? url, string? key)
            => (await Assert.ThrowsAsync<AiConfigurationException>(() => Tester(Settings(Cloud), handler).TestAsync(kind, url, key, default))).Code;
        Assert.Equal("provider_not_configurable", await CodeAsync(AiProviderKind.Fake, null, null));
        Assert.Equal("provider_not_applicable", await CodeAsync(AiProviderKind.Sparky, null, null));
        Assert.Equal("url_scheme_not_allowed", await CodeAsync(AiProviderKind.OpenRouter, "http://openrouter.ai/api/v1", "k"));
        Assert.Equal("url_host_not_allowed", await CodeAsync(AiProviderKind.OpenRouter, "https://127.0.0.1/v1", "k"));
        Assert.Equal("invalid_api_key", await CodeAsync(AiProviderKind.OpenRouter, null, "bad key"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_candidate_test_never_sends_the_stored_key_to_another_host_and_is_not_remembered()
    {
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, "{}"));
        var settings = new AiProviderSettings(OpenRouterTests.Deployment([.. Cloud, ("Ai:OpenRouter:AllowedHosts:0", "proxy.example.test")]), null, Protector());
        var tester = Tester(settings, handler);

        var refused = await Assert.ThrowsAsync<AiConfigurationException>(() =>
            tester.TestAsync(AiProviderKind.OpenRouter, "https://proxy.example.test/v1", null, default));
        Assert.Equal((422, "api_key_required"), (refused.Status, refused.Code));
        Assert.Empty(handler.Requests);

        var ok = await tester.TestAsync(AiProviderKind.OpenRouter, "https://proxy.example.test/v1", "candidate-key-not-real", default);
        Assert.True(ok.Ok);
        Assert.Equal(("https://proxy.example.test/v1/key", "Bearer candidate-key-not-real"),
            (handler.Requests.Single().Uri!.ToString(), handler.Requests.Single().Authorization));
        Assert.Null(settings.LastTest(AiProviderKind.OpenRouter));
    }

    // ---------------------------------------------------------------- security review fixes

    [Fact]
    public void Panel_urls_for_sparky_follow_the_deployment_http_flag_and_never_point_at_the_local_machine()
    {
        Assert.Null(AiProviderUrl.TryNormalize(AiProviderKind.Sparky, "http://llama.lan:8080/v1", [], false, out var scheme));
        Assert.Equal("url_scheme_not_allowed", scheme);
        Assert.NotNull(AiProviderUrl.TryNormalize(AiProviderKind.Sparky, "http://llama.lan:8080/v1", [], true, out _));
        Assert.NotNull(AiProviderUrl.TryNormalize(AiProviderKind.Sparky, "https://llama.lan/v1", [], false, out _));
        // The flag never opens plain http for the cloud.
        Assert.Null(AiProviderUrl.TryNormalize(AiProviderKind.OpenRouter, "http://openrouter.ai/api/v1", [], true, out var cloud));
        Assert.Equal("url_scheme_not_allowed", cloud);
        Assert.False(Settings(Cloud).AllowPrivateHttp(AiProviderKind.OpenRouter));

        foreach (var loopback in new[]
                 {
                     "http://127.0.0.1:8080/v1", "http://127.1.2.3/v1", "http://localhost:8080/v1", "http://LOCALHOST./v1", "http://api.localhost/v1",
                     "http://[::1]:8080/v1", "http://[::ffff:127.0.0.1]/v1", "https://127.0.0.1/v1"
                 })
        {
            Assert.Null(AiProviderUrl.TryNormalize(AiProviderKind.Sparky, loopback, [], true, out var error));
            Assert.Equal("url_host_not_allowed", error);
        }

        // A stored URL that the deployment no longer allows (flag off) or that points at loopback is not usable.
        var row = Row(AiProviderKind.Sparky, 1, url: "http://llama.lan:8080/v1", mode: AiProviderSettingsRow.KeyNone);
        var off = Settings(SparkyBase);
        off.Apply([row]);
        Assert.False(off.Get(AiProviderKind.Sparky).UrlAllowed);
        Assert.Null(off.Connection(AiProviderKind.Sparky));
        var on = Settings([.. SparkyBase, ("Ai:Sparky:AllowPrivateHttp", "true")]);
        on.Apply([row]);
        Assert.Equal("http://llama.lan:8080/v1", on.Connection(AiProviderKind.Sparky)!.BaseUrl);
        on.Apply([Row(AiProviderKind.Sparky, 2, url: "http://127.0.0.1:8080/v1", mode: AiProviderSettingsRow.KeyNone)]);
        Assert.Null(on.Connection(AiProviderKind.Sparky));

        // Only the deployment itself may use loopback.
        var local = Settings(("Ai:Mode", "Sparky"), ("Ai:Sparky:BaseUrl", "http://127.0.0.1:8080/v1"), ("Ai:Sparky:AllowPrivateHttp", "true"),
            ("Ai:Sparky:Models:0:Alias", "local"), ("Ai:Sparky:Models:0:Id", "local"), ("Ai:Sparky:Models:0:Specialists:0", "ProductResolver"));
        Assert.Equal("http://127.0.0.1:8080/v1", local.Connection(AiProviderKind.Sparky)!.BaseUrl);
    }

    [Fact]
    public async Task The_sparky_transport_reaches_loopback_only_for_the_host_of_the_deployment_endpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1/models";

        using (var blocked = new HttpClient(AiProviderTransports.SparkyHandler()))
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => blocked.GetAsync(url));
            Assert.Contains("private address", Messages(failure), StringComparison.Ordinal);
            Assert.False(listener.Pending());
        }
        using (var other = new HttpClient(AiProviderTransports.SparkyHandler("llama.lan")))
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => other.GetAsync(url));
            Assert.False(listener.Pending());
        }
        using var allowed = new HttpClient(AiProviderTransports.SparkyHandler("127.0.0.1")) { Timeout = TimeSpan.FromSeconds(5) };
        var accepting = listener.AcceptTcpClientAsync();
        var sending = allowed.GetAsync(url);
        using (await accepting.WaitAsync(TimeSpan.FromSeconds(5))) { }
        await Assert.ThrowsAnyAsync<Exception>(() => sending);

        static string Messages(Exception exception)
        {
            var parts = new List<string>();
            for (var current = exception; current is not null; current = current.InnerException) parts.Add(current.Message);
            return string.Join(" | ", parts);
        }
    }

    [Fact]
    public async Task A_provider_refuses_a_call_pinned_with_another_settings_version_than_the_connection_it_would_use()
    {
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-not-real", 1, 5);
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, ChatReply));
        var provider = new OpenRouterProvider(new HttpClient(chat), () => connection);

        var stale = await provider.InvokeAsync(ProductRequest("acme/text-model") with { SettingsVersion = 4 }, default);
        Assert.Equal((AiFailureCode.Unavailable, AiHarness.SettingsChangedDetail), (stale.Failure?.Code, stale.Failure?.Detail));
        Assert.Empty(chat.Requests);
        Assert.Null((await provider.InvokeAsync(ProductRequest("acme/text-model") with { SettingsVersion = 5 }, default)).Failure);
        Assert.Null((await provider.InvokeAsync(ProductRequest("acme/text-model"), default)).Failure);
        Assert.Equal(2, chat.Requests.Count);

        // Sparky: the client (URL and key) is taken from the same snapshot whose version is compared.
        var deployment = OpenRouterTests.Deployment(SparkyKeyed);
        using var router = new AiProviderRouter(deployment, new FakeAiProvider(), settings: new AiProviderSettings(deployment, null, Protector()));
        var pin = deployment.Models[0].Pin(AiSpecialist.ProductResolver, AiProviderKind.Sparky);
        var refused = await router.InvokeAsync(ProductRequest("local") with { Pin = pin, SettingsVersion = 3 }, default);
        Assert.Equal((AiFailureCode.Unavailable, AiHarness.SettingsChangedDetail), (refused.Failure?.Code, refused.Failure?.Detail));
    }

    // ---------------------------------------------------------------- version fence

    [Fact]
    public void A_pin_is_current_only_while_the_settings_of_its_provider_keep_the_recorded_version()
    {
        var settings = Settings(Cloud);
        var router = new AiProviderRouter(OpenRouterTests.Deployment(Cloud), new FakeAiProvider(), null, null, settings);
        var store = new AiConfigurationStore(null!, router, new OpenRouterTests.ManualClock());
        var cloudPin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/x", "acme/x", true, "v");
        var fakePin = cloudPin with { Provider = AiProviderKind.Fake };
        var sparkyPin = cloudPin with { Provider = AiProviderKind.Sparky };
        var id = Guid.NewGuid().ToString("N");

        Assert.True(store.ProviderSettingsCurrent($"ai-{id}", cloudPin));
        settings.Apply([Row(AiProviderKind.OpenRouter, 1)]);
        Assert.False(store.ProviderSettingsCurrent($"ai-{id}", cloudPin));
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}.o1", cloudPin));
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}", sparkyPin));
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}", fakePin));
        settings.Apply([Row(AiProviderKind.OpenRouter, 2, overridden: false)]);
        Assert.False(store.ProviderSettingsCurrent($"ai-{id}.o1", cloudPin));
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}.o2", cloudPin));
        settings.Apply([Row(AiProviderKind.OpenRouter, 2), Row(AiProviderKind.Sparky, 4)]);
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}.o2", cloudPin));
        Assert.False(store.ProviderSettingsCurrent($"ai-{id}.o2", sparkyPin));
        Assert.True(store.ProviderSettingsCurrent($"ai-{id}.o2.s4", sparkyPin));
    }
}

/// <summary>Database and HTTP behaviour of the provider settings against the shared test host.</summary>
[Collection(nameof(IdentityDatabase))]
public sealed class AiProviderSettingsHttpTests(IdentityDatabase factory)
{
    private const string Key = "sk-or-test-key-not-real-0001";
    private static readonly (string, string?)[] CloudConfig = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real")];

    private async Task<IdentityDatabase.TestAccount> CreateAdminAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var account = IdentityDatabase.TestAccount.Create(withWorkspace: false);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>();
        Assert.True((await users.CreateAsync(new BasketUser
        {
            Id = account.Id, UserName = account.Email, Email = account.Email, EmailConfirmed = true
        }, account.Password)).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        db.AccountGrants.Add(new AccountGrant { UserId = account.Id, Capability = AccountCapability.AiConfigurationAdmin });
        await db.SaveChangesAsync();
        return account;
    }

    private static string Url(string provider, string suffix = "") => $"/api/v1/admin/ai/providers/{provider}/settings{suffix}";

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string? etag, string? csrf)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (etag is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue(etag));
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private async Task ResyncHostAsync(BasketDbContext db)
        => factory.Services.GetRequiredService<AiProviderSettings>().Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());

    [PostgresFact]
    public async Task Only_the_ai_administrator_can_read_write_reset_or_test_provider_settings()
    {
        using var ordinary = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(ordinary, factory.AccountA);
        var csrf = await IdentityHttpTests.GetCsrfAsync(ordinary);
        Assert.Equal(HttpStatusCode.Forbidden, (await ordinary.GetAsync(Url("OpenRouter"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(ordinary, HttpMethod.Put, Url("OpenRouter"),
            new { url = "https://openrouter.ai/api/v1", enabled = true }, "\"0\"", csrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(ordinary, HttpMethod.Delete, Url("OpenRouter"), null, "\"0\"", csrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(ordinary, HttpMethod.Post, Url("OpenRouter", "/test"), new { }, null, csrf)).StatusCode);
        using var anonymous = factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url("OpenRouter"))).StatusCode);
    }

    [PostgresFact]
    public async Task Settings_are_saved_applied_without_restart_never_returned_and_stored_encrypted()
    {
        using var admin = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(admin, await CreateAdminAsync());
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);
        var etag = "";
        try
        {
            using var initial = await admin.GetAsync(Url("OpenRouter"));
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            etag = initial.Headers.ETag!.Tag;
            var first = await JsonAsync(initial);
            Assert.Equal(AiProviderUrl.OpenRouterDefault, first.GetProperty("url").GetString());
            Assert.Equal(AiProviderUrl.OpenRouterDefault, first.GetProperty("defaultUrl").GetString());
            Assert.Equal(("disabled", "default", false), (first.GetProperty("state").GetString(), first.GetProperty("source").GetString(),
                first.GetProperty("hasApiKey").GetBoolean()));
            Assert.False(first.TryGetProperty("apiKey", out _));

            // Input validation and concurrency.
            var save = new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "replace", apiKey = Key };
            Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), save, null, csrf)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), save, "\"not-a-version\"", csrf)).StatusCode);
            async Task<(HttpStatusCode, string?)> TryAsync(string provider, object body)
            {
                using var response = await SendAsync(admin, HttpMethod.Put, Url(provider), body, etag, csrf);
                return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? null : await CodeAsync(response));
            }
            Assert.Equal((HttpStatusCode.BadRequest, "url_scheme_not_allowed"), await TryAsync("OpenRouter", new { url = "http://openrouter.ai/api/v1", enabled = true }));
            Assert.Equal((HttpStatusCode.BadRequest, "url_host_not_allowed"), await TryAsync("OpenRouter", new { url = "https://evil.example.test/v1", enabled = true }));
            Assert.Equal((HttpStatusCode.BadRequest, "url_host_not_allowed"), await TryAsync("OpenRouter", new { url = "https://169.254.169.254/v1", enabled = true }));
            Assert.Equal((HttpStatusCode.BadRequest, "url_credentials_not_allowed"), await TryAsync("OpenRouter", new { url = "https://u:p@openrouter.ai/api/v1", enabled = true }));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_settings"), await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault }));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_api_key"), await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "replace" }));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_api_key"), await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "keep", apiKey = Key }));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_api_key"), await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "replace", apiKey = "has space" }));
            Assert.Equal(HttpStatusCode.BadRequest, (await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "explode" })).Item1);
            Assert.Equal(HttpStatusCode.BadRequest, (await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = 1 })).Item1);
            Assert.Equal(HttpStatusCode.BadRequest, (await TryAsync("OpenRouter", new { url = AiProviderUrl.OpenRouterDefault, enabled = true, extra = 1 })).Item1);
            Assert.Equal((HttpStatusCode.BadRequest, "provider_not_configurable"), await TryAsync("Fake", save));
            Assert.Equal((HttpStatusCode.BadRequest, "invalid_provider"), await TryAsync("Bogus", save));
            Assert.Equal((HttpStatusCode.Conflict, "provider_not_applicable"), await TryAsync("Sparky", new { url = "http://llama.lan/v1", enabled = true }));

            // Save with a write-only key.
            using var saved = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), save, etag, csrf);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var savedText = await saved.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Key, savedText, StringComparison.Ordinal);
            Assert.NotEqual(etag, saved.Headers.ETag!.Tag);
            var view = JsonDocument.Parse(savedText).RootElement;
            Assert.Equal(("configured", "database", "database", "database", true),
                (view.GetProperty("state").GetString(), view.GetProperty("source").GetString(), view.GetProperty("apiKeySource").GetString(),
                    view.GetProperty("enabledSource").GetString(), view.GetProperty("hasApiKey").GetBoolean()));
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), save, etag, csrf)).StatusCode);
            var current = saved.Headers.ETag!.Tag;

            // Applied to the running process: no restart, and the provider list reflects it.
            var providers = await (await admin.GetAsync("/api/v1/admin/ai/providers")).Content.ReadAsStringAsync();
            Assert.DoesNotContain(Key, providers, StringComparison.Ordinal);
            using (var list = JsonDocument.Parse(providers))
            {
                var cloud = list.RootElement.EnumerateArray().Single(row => row.GetProperty("kind").GetString() == "OpenRouter");
                Assert.True(cloud.GetProperty("enabled").GetBoolean() && cloud.GetProperty("configured").GetBoolean() && cloud.GetProperty("available").GetBoolean());
            }
            var again = await (await admin.GetAsync(Url("OpenRouter"))).Content.ReadAsStringAsync();
            Assert.DoesNotContain(Key, again, StringComparison.Ordinal);

            // At rest: Data Protection ciphertext, readable only with the application key ring.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var row = await db.Set<AiProviderSettingsRow>().AsNoTracking().SingleAsync(item => item.Provider == "OpenRouter");
                Assert.Equal(("database", true), (row.ApiKeyMode, row.ApiKeyProtected is not null));
                Assert.DoesNotContain(Key, row.ApiKeyProtected!, StringComparison.Ordinal);
                Assert.Equal(Key, scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>().TryUnprotect(AiProviderKind.OpenRouter, row.ApiKeyProtected!));
            }

            // Keep (default action) leaves the key; remove drops it; the provider is then enabled but not configured.
            using var kept = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), new { url = AiProviderUrl.OpenRouterDefault, enabled = true }, current, csrf);
            Assert.Equal("database", (await JsonAsync(kept)).GetProperty("apiKeySource").GetString());
            using var removed = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "remove" }, kept.Headers.ETag!.Tag, csrf);
            var removedView = await JsonAsync(removed);
            Assert.Equal(("notConfigured", false, "default"), (removedView.GetProperty("state").GetString(), removedView.GetProperty("hasApiKey").GetBoolean(),
                removedView.GetProperty("apiKeySource").GetString()));
            using var providersAfter = JsonDocument.Parse(await (await admin.GetAsync("/api/v1/admin/ai/providers")).Content.ReadAsStringAsync());
            var unconfigured = providersAfter.RootElement.EnumerateArray().Single(row => row.GetProperty("kind").GetString() == "OpenRouter");
            Assert.Equal((true, false, false, "not_configured"), (unconfigured.GetProperty("enabled").GetBoolean(), unconfigured.GetProperty("configured").GetBoolean(),
                unconfigured.GetProperty("available").GetBoolean(), unconfigured.GetProperty("reason").GetString()));
            using var useDeployment = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = false, apiKeyAction = "useDeployment" }, removed.Headers.ETag!.Tag, csrf);
            var deploymentView = await JsonAsync(useDeployment);
            // The deployment of the test host has no key: the mode is "use the deployment key", but there is none to use.
            Assert.Equal(("disabled", "deployment", false), (deploymentView.GetProperty("state").GetString(),
                deploymentView.GetProperty("apiKeySource").GetString(), deploymentView.GetProperty("hasApiKey").GetBoolean()));

            // Reset: the deployment configuration (here: nothing) applies again; the version moves forward.
            using var reset = await SendAsync(admin, HttpMethod.Delete, Url("OpenRouter"), null, useDeployment.Headers.ETag!.Tag, csrf);
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
            var resetView = await JsonAsync(reset);
            Assert.Equal(("default", "disabled"), (resetView.GetProperty("source").GetString(), resetView.GetProperty("state").GetString()));
            Assert.NotEqual(useDeployment.Headers.ETag!.Tag, reset.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(admin, HttpMethod.Delete, Url("OpenRouter"), null, null, csrf)).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(admin, HttpMethod.Delete, Url("OpenRouter"), null, useDeployment.Headers.ETag!.Tag, csrf)).StatusCode);
        }
        finally
        {
            using var latest = await admin.GetAsync(Url("OpenRouter"));
            using var cleanup = await SendAsync(admin, HttpMethod.Delete, Url("OpenRouter"), null, latest.Headers.ETag!.Tag, csrf);
            Assert.Equal(HttpStatusCode.OK, cleanup.StatusCode);
        }
    }

    [PostgresFact]
    public async Task The_connection_test_validates_before_any_network_call_and_is_rate_limited()
    {
        using var admin = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(admin, await CreateAdminAsync());
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);
        using var invalid = await SendAsync(admin, HttpMethod.Post, Url("OpenRouter", "/test"), new { url = "http://openrouter.ai/api/v1", apiKey = "k" }, null, csrf);
        Assert.Equal((HttpStatusCode.BadRequest, "url_scheme_not_allowed"), (invalid.StatusCode, await CodeAsync(invalid)));
        using var needsKey = await SendAsync(admin, HttpMethod.Post, Url("OpenRouter", "/test"), new { url = "https://127.0.0.1/v1" }, null, csrf);
        Assert.Equal((HttpStatusCode.BadRequest, "url_host_not_allowed"), (needsKey.StatusCode, await CodeAsync(needsKey)));
        using var notConfigured = await SendAsync(admin, HttpMethod.Post, Url("OpenRouter", "/test"), new { }, null, csrf);
        Assert.Equal(HttpStatusCode.OK, notConfigured.StatusCode);
        Assert.Equal("not_configured", (await JsonAsync(notConfigured)).GetProperty("status").GetString());

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            using var response = await SendAsync(admin, HttpMethod.Post, Url("OpenRouter", "/test"), new { url = "http://x" }, null, csrf);
            statuses.Add(response.StatusCode);
        }
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }

    [PostgresFact]
    public async Task The_store_enforces_key_rules_keeps_versions_and_logs_changes_without_the_key()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var protector = scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>();
        var deployment = OpenRouterTests.Deployment([("Ai:OpenRouter:ApiKey", "deploy-key-not-real"), ("Ai:OpenRouter:AllowedHosts:0", "proxy.example.test")]);
        var settings = new AiProviderSettings(deployment, null, protector);
        settings.Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());
        var log = new CaptureLogger<AiProviderSettingsStore>();
        var store = new AiProviderSettingsStore(db, settings, protector, TimeProvider.System, log);
        const string proxy = "https://proxy.example.test/v1";
        try
        {
            var version = store.Get(AiProviderKind.OpenRouter).Version;
            async Task<string?> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<AiConfigurationException>(action)).Code;
            Task<AiProviderSettingsView> Save(string url, AiApiKeyAction action, string? key = null, long? expected = null, string? stampOverride = null)
                => store.SaveAsync(AiProviderKind.OpenRouter, new AiProviderSettingsChange(url, true, action, key),
                    expected ?? store.Get(AiProviderKind.OpenRouter).Version, account.Id, stampOverride ?? stamp, default);

            // First save keeps resolving to the deployment key.
            var first = await Save(AiProviderUrl.OpenRouterDefault, AiApiKeyAction.Keep);
            Assert.Equal((AiSettingsSource.Database, AiSettingsSource.Deployment, true, version + 1),
                (first.Source, first.ApiKeySource, first.HasApiKey, first.Version));
            // The key never follows the URL to another host silently (keep, or the deployment key).
            Assert.Equal("api_key_required", await CodeOf(() => Save(proxy, AiApiKeyAction.Keep)));
            Assert.Equal("api_key_required", await CodeOf(() => Save(proxy, AiApiKeyAction.UseDeployment)));
            Assert.Equal("settings_version_mismatch", await CodeOf(() => Save(AiProviderUrl.OpenRouterDefault, AiApiKeyAction.Keep, expected: version)));
            Assert.Equal("forbidden", await CodeOf(() => Save(AiProviderUrl.OpenRouterDefault, AiApiKeyAction.Keep, stampOverride: "wrong-stamp")));
            Assert.Equal("url_host_not_allowed", await CodeOf(() => Save("https://other.example.test/v1", AiApiKeyAction.Replace, Key)));

            var moved = await Save(proxy, AiApiKeyAction.Replace, Key);
            Assert.Equal((proxy, AiSettingsSource.Database), (moved.Url, moved.ApiKeySource));
            Assert.Equal(proxy, settings.Connection(AiProviderKind.OpenRouter)!.BaseUrl);
            Assert.Equal(Key, settings.Connection(AiProviderKind.OpenRouter)!.ApiKey);
            var kept = await Save(proxy, AiApiKeyAction.Keep);
            Assert.Equal(AiSettingsSource.Database, kept.ApiKeySource);
            var removed = await Save(proxy, AiApiKeyAction.Remove);
            Assert.Equal((false, AiProviderConfigState.NotConfigured, AiSettingsSource.Default), (removed.HasApiKey, removed.State, removed.ApiKeySource));
            var back = await Save(AiProviderUrl.OpenRouterDefault, AiApiKeyAction.UseDeployment);
            Assert.Equal((true, AiSettingsSource.Deployment), (back.HasApiKey, back.ApiKeySource));

            var reset = await store.ResetAsync(AiProviderKind.OpenRouter, back.Version, account.Id, stamp, default);
            Assert.Equal((AiSettingsSource.Deployment, AiProviderConfigState.Disabled, back.Version + 1), (reset.Source, reset.State, reset.Version));
            var tombstone = await db.Set<AiProviderSettingsRow>().AsNoTracking().SingleAsync(row => row.Provider == "OpenRouter");
            Assert.Equal((false, null, null), (tombstone.Overridden, tombstone.BaseUrl, tombstone.ApiKeyProtected));

            // Every change is logged with provider, actor and what happened to the key, never the key.
            var lines = string.Join('\n', log.Lines);
            Assert.DoesNotContain(Key, lines, StringComparison.Ordinal);
            Assert.DoesNotContain("deploy-key", lines, StringComparison.Ordinal);
            Assert.Contains(log.Lines, line => line.Contains("OpenRouter", StringComparison.Ordinal) && line.Contains(account.Id.ToString(), StringComparison.Ordinal) &&
                                               line.Contains("Replace", StringComparison.Ordinal) && line.Contains("key changed True", StringComparison.Ordinal));
            Assert.Contains(log.Lines, line => line.Contains("reset", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var row in await db.Set<AiProviderSettingsRow>().Where(item => item.Overridden).ToListAsync())
            {
                row.Overridden = false;
                row.BaseUrl = null;
                row.ApiKeyProtected = null;
                row.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
                row.Enabled = false;
                row.Version++;
            }
            await db.SaveChangesAsync();
            await ResyncHostAsync(db);
        }
    }

    [PostgresFact]
    public async Task The_key_ring_is_persistent_certificate_protected_and_readable_after_a_restart()
    {
        var provider = factory.Services.GetRequiredService<IDataProtectionProvider>();
        Assert.IsNotType<EphemeralDataProtectionProvider>(provider);
        var protector = factory.Services.GetRequiredService<AiProviderKeyProtector>();
        var cipher = protector.Protect(AiProviderKind.OpenRouter, Key);

        var keyFiles = Directory.GetFiles(factory.KeyDirectory, "key-*.xml");
        Assert.NotEmpty(keyFiles);
        foreach (var file in keyFiles)
        {
            var text = await File.ReadAllTextAsync(file);
            Assert.Contains("EncryptedData", text, StringComparison.Ordinal); // keys at rest are encrypted with the certificate
            Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        }

        // "Restart": a new provider over the same directory and certificate reads what the old process stored.
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(factory.CertificatePath, factory.CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        var restarted = DataProtectionProvider.Create(new DirectoryInfo(factory.KeyDirectory),
            builder => builder.SetApplicationName("bBasket.Web").ProtectKeysWithCertificate(certificate));
        Assert.Equal(Key, new AiProviderKeyProtector(restarted).TryUnprotect(AiProviderKind.OpenRouter, cipher));
        // The ephemeral ring of an unconfigured host cannot read it (the reason the panel needs the persistent one).
        Assert.Null(new AiProviderKeyProtector(new EphemeralDataProtectionProvider()).TryUnprotect(AiProviderKind.OpenRouter, cipher));
    }

    [PostgresFact]
    public async Task Queued_and_running_jobs_fail_explicitly_when_the_provider_settings_change_after_they_were_pinned()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var clock = new OpenRouterTests.ManualClock();
        var deployment = OpenRouterTests.Deployment(CloudConfig);
        var settings = new AiProviderSettings(deployment, null, AiProviderSettingsTests.Protector());
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, AiProviderSettingsTests.ChatReply));
        var catalog = new OpenRouterCatalog(new HttpClient(new OpenRouterTests.StubHandler(_ =>
            OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson))), "k-not-real", clock);
        var race = false;
        Func<AiProviderConnection?> connection = () =>
        {
            // A change that lands after the harness verified the pin and before the provider resolves URL and key.
            if (race)
            {
                race = false;
                settings.Apply([AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 4)]);
            }
            return settings.Connection(AiProviderKind.OpenRouter);
        };
        var router = new AiProviderRouter(deployment, new FakeAiProvider(), new OpenRouterProvider(new HttpClient(chat), connection, catalog.SupportsTemperature),
            catalog, settings);
        var store = new AiConfigurationStore(db, router, clock);
        var fakeOnly = new AiConfigurationStore(db, new AiProviderRouter(OpenRouterTests.Deployment(), new FakeAiProvider(), (TimeProvider?)null, null), clock);
        var harness = new AiHarness(router, NullLogger<AiHarness>.Instance, store, null, clock, null);
        var input = new AiInput("synthetic", [], new HashSet<string>(), new HashSet<string>());
        async Task RestoreAsync()
        {
            foreach (var specialist in Enum.GetValues<AiSpecialist>())
                await fakeOnly.SaveAsync(specialist, null, "fake-v1", (await fakeOnly.GetAsync(default)).Version, account.Id, stamp, default);
        }
        Task<AiResult<AiProductResolution>> Run(string snapshot)
            => harness.RunReservedAsync(AiContracts.Products, snapshot, Guid.NewGuid(), clock.GetUtcNow().AddMinutes(5), input,
                _ => Task.FromResult(true), default);

        try
        {
            await RestoreAsync();
            await store.SaveAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/text-model:free",
                (await store.GetAsync(default)).Version, account.Id, stamp, default);

            // Queued job: pinned before the change, runs after it.
            var queued = await store.PinCurrentAsync([AiSpecialist.ProductResolver], default);
            Assert.DoesNotContain('.', queued);
            settings.Apply([AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 1)]);
            var refused = await Run(queued);
            Assert.Equal((AiFailureCode.Unavailable, "provider_settings_changed"), (refused.Failure?.Code, refused.Failure?.Detail));
            Assert.Empty(chat.Requests);

            // Running job: first call fine, the settings change, the next call is refused and nothing is sent.
            var running = await store.PinCurrentAsync([AiSpecialist.ProductResolver], default);
            Assert.EndsWith(".o1", running, StringComparison.Ordinal);
            Assert.NotNull((await Run(running)).Value);
            Assert.Single(chat.Requests);
            settings.Apply([AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 2)]);
            var second = await Run(running);
            Assert.Equal("provider_settings_changed", second.Failure?.Detail);
            Assert.Single(chat.Requests);

            // A reset is a change too; unrelated provider changes are not.
            var afterReset = await store.PinCurrentAsync([AiSpecialist.ProductResolver], default);
            settings.Apply([AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 2), AiProviderSettingsTests.Row(AiProviderKind.Sparky, 9)]);
            Assert.NotNull((await Run(afterReset)).Value);
            settings.Apply([AiProviderSettingsTests.Row(AiProviderKind.OpenRouter, 3, overridden: false)]);
            Assert.Equal("provider_settings_changed", (await Run(afterReset)).Failure?.Detail);

            // Race: the settings change between the check and the call. The provider compares the version of the connection it
            // resolves with the one the harness verified, so nothing is sent to the new endpoint or with the new key.
            var raced = await store.PinCurrentAsync([AiSpecialist.ProductResolver], default);
            Assert.EndsWith(".o3", raced, StringComparison.Ordinal);
            var sent = chat.Requests.Count;
            race = true;
            var lost = await Run(raced);
            Assert.Equal((AiFailureCode.Unavailable, "provider_settings_changed"), (lost.Failure?.Code, lost.Failure?.Detail));
            Assert.Equal(sent, chat.Requests.Count);
            Assert.Equal(4, settings.Version(AiProviderKind.OpenRouter));
        }
        finally { await RestoreAsync(); }
    }

    [PostgresFact]
    public async Task A_key_never_follows_a_new_host_even_without_a_previous_url_or_when_it_cannot_be_read()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var protector = scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>();
        // Sparky with a key from the deployment and no deployment URL: the panel provides the destination.
        var deployment = OpenRouterTests.Deployment([.. AiProviderSettingsTests.SparkyBase.Where(item => item.Item1 != "Ai:Sparky:BaseUrl"),
            ("Ai:Sparky:ApiKey", "deploy-sparky-key-not-real")]);
        var settings = new AiProviderSettings(deployment, null, protector);
        settings.Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());
        var store = new AiProviderSettingsStore(db, settings, protector, TimeProvider.System, NullLogger<AiProviderSettingsStore>.Instance);
        const string hostA = "https://sparky-a.example.test/v1";
        const string hostB = "https://sparky-b.example.test/v1";
        async Task<long> VersionAsync() => (await db.Set<AiProviderSettingsRow>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Provider == "Sparky"))?.Version ?? 0;
        async Task<string?> CodeAsync(AiProviderSettingsStore target, string url, AiApiKeyAction action, string? key = null)
        {
            try
            {
                await target.SaveAsync(AiProviderKind.Sparky, new AiProviderSettingsChange(url, true, action, key), await VersionAsync(), account.Id, stamp, default);
                return null;
            }
            catch (AiConfigurationException exception) { return exception.Code; }
        }
        try
        {
            // The deployment key must not be sent to an arbitrary host by keeping or re-selecting it.
            Assert.Equal("api_key_required", await CodeAsync(store, hostA, AiApiKeyAction.Keep));
            Assert.Equal("api_key_required", await CodeAsync(store, hostA, AiApiKeyAction.UseDeployment));
            Assert.Null(settings.Connection(AiProviderKind.Sparky));
            // Explicit choices are fine: no key, or a new one for that host.
            Assert.Null(await CodeAsync(store, hostA, AiApiKeyAction.Remove));
            Assert.Null(settings.Get(AiProviderKind.Sparky).ApiKey);
            Assert.Null(await CodeAsync(store, hostA, AiApiKeyAction.Replace, "stored-key-not-real"));
            Assert.Equal("stored-key-not-real", settings.Connection(AiProviderKind.Sparky)!.ApiKey);
            Assert.Equal("api_key_required", await CodeAsync(store, hostB, AiApiKeyAction.Keep));
            Assert.Null(await CodeAsync(store, hostA, AiApiKeyAction.Keep));

            // Another key ring (stored key unreadable): the ciphertext is still a key and must not follow a host change either.
            var blind = new AiProviderSettings(deployment, null, AiProviderSettingsTests.Protector());
            blind.Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());
            Assert.True(blind.Get(AiProviderKind.Sparky).KeyUnreadable);
            var blindStore = new AiProviderSettingsStore(db, blind, protector, TimeProvider.System, NullLogger<AiProviderSettingsStore>.Instance);
            Assert.Equal("api_key_required", await CodeAsync(blindStore, hostB, AiApiKeyAction.Keep));
            Assert.Equal("api_key_required", await CodeAsync(blindStore, hostB, AiApiKeyAction.UseDeployment));
            var row = await db.Set<AiProviderSettingsRow>().AsNoTracking().SingleAsync(item => item.Provider == "Sparky");
            Assert.Equal((hostA, AiProviderSettingsRow.KeyDatabase), (row.BaseUrl, row.ApiKeyMode));
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var stored in await db.Set<AiProviderSettingsRow>().Where(item => item.Overridden).ToListAsync())
            {
                stored.Overridden = false;
                stored.BaseUrl = null;
                stored.ApiKeyProtected = null;
                stored.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
                stored.Enabled = false;
                stored.Version++;
            }
            await db.SaveChangesAsync();
            await ResyncHostAsync(db);
        }
    }

    // ---------------------------------------------------------------- OR11 / ADR-35: data-retention policy

    [PostgresFact]
    public async Task The_data_policy_is_protected_by_default_needs_an_acknowledgement_to_relax_and_only_for_the_administrator()
    {
        using var ordinary = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(ordinary, factory.AccountA);
        var ordinaryCsrf = await IdentityHttpTests.GetCsrfAsync(ordinary);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(ordinary, HttpMethod.Put, Url("OpenRouter"),
            new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "permissive", acknowledgeDataMode = true }, "\"0\"", ordinaryCsrf)).StatusCode);

        using var admin = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(admin, await CreateAdminAsync());
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);
        try
        {
            using var initial = await admin.GetAsync(Url("OpenRouter"));
            var etag = initial.Headers.ETag!.Tag;
            var policy = (await JsonAsync(initial)).GetProperty("dataPolicy");
            Assert.Equal(("protected", "deny", true, "default"), (policy.GetProperty("mode").GetString(), policy.GetProperty("dataCollection").GetString(),
                policy.GetProperty("zdr").GetBoolean(), policy.GetProperty("source").GetString()));

            async Task<(HttpStatusCode, string?)> PutAsync(object body, string tag)
            {
                using var response = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"), body, tag, csrf);
                return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? null : await CodeAsync(response));
            }

            // A first save without dataMode stays protected (and the source is now the database).
            using var first = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = true, apiKeyAction = "replace", apiKey = Key }, etag, csrf);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            policy = (await JsonAsync(first)).GetProperty("dataPolicy");
            Assert.Equal(("protected", "database"), (policy.GetProperty("mode").GetString(), policy.GetProperty("source").GetString()));
            var current = first.Headers.ETag!.Tag;

            // Relaxing needs an explicit acknowledgement; malformed values are 400, nothing changes.
            var relax = new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "permissive" };
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "data_mode_ack_required"), await PutAsync(relax, current));
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "data_mode_ack_required"),
                await PutAsync(new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "permissive", acknowledgeDataMode = false }, current));
            Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "allow" }, current)).Item1);
            Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = 1 }, current)).Item1);
            Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "PERMISSIVE" }, current)).Item1);
            // A repeated member is refused, not read "last one wins": a proxy or a log reading the first one would see another consent.
            using (var duplicated = new HttpRequestMessage(HttpMethod.Put, Url("OpenRouter")))
            {
                duplicated.Content = new StringContent(
                    $$"""{"url":"{{AiProviderUrl.OpenRouterDefault}}","enabled":true,"dataMode":"permissive","acknowledgeDataMode":false,"acknowledgeDataMode":true}""",
                    System.Text.Encoding.UTF8, "application/json");
                duplicated.Headers.IfMatch.Add(new EntityTagHeaderValue(current));
                duplicated.Headers.Add("X-CSRF-TOKEN", csrf);
                using var refused = await admin.SendAsync(duplicated);
                Assert.Equal((HttpStatusCode.BadRequest, "invalid_settings"), (refused.StatusCode, await CodeAsync(refused)));
            }
            using (var unchanged = await admin.GetAsync(Url("OpenRouter")))
                Assert.Equal(("protected", current), ((await JsonAsync(unchanged)).GetProperty("dataPolicy").GetProperty("mode").GetString(), unchanged.Headers.ETag!.Tag));

            // Explicit and acknowledged: permissive, with the values really sent, a new version, and applied to the running host.
            using var permissive = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "permissive", acknowledgeDataMode = true }, current, csrf);
            Assert.Equal(HttpStatusCode.OK, permissive.StatusCode);
            policy = (await JsonAsync(permissive)).GetProperty("dataPolicy");
            Assert.Equal(("permissive", "allow", false, "database"), (policy.GetProperty("mode").GetString(), policy.GetProperty("dataCollection").GetString(),
                policy.GetProperty("zdr").GetBoolean(), policy.GetProperty("source").GetString()));
            Assert.NotEqual(current, permissive.Headers.ETag!.Tag);
            Assert.Equal(AiDataMode.Permissive, factory.Services.GetRequiredService<AiProviderSettings>().Connection(AiProviderKind.OpenRouter)!.DataMode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiProviderSettingsRow>().AsNoTracking()
                    .SingleAsync(item => item.Provider == "OpenRouter");
                Assert.Equal("permissive", stored.DataMode);
            }

            // Saving something else keeps the mode (absent = keep, no acknowledgement needed to stay permissive).
            using var kept = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = true }, permissive.Headers.ETag!.Tag, csrf);
            Assert.Equal("permissive", (await JsonAsync(kept)).GetProperty("dataPolicy").GetProperty("mode").GetString());

            // Back to protected needs no acknowledgement.
            using var back = await SendAsync(admin, HttpMethod.Put, Url("OpenRouter"),
                new { url = AiProviderUrl.OpenRouterDefault, enabled = true, dataMode = "protected" }, kept.Headers.ETag!.Tag, csrf);
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            policy = (await JsonAsync(back)).GetProperty("dataPolicy");
            Assert.Equal(("protected", "deny", true), (policy.GetProperty("mode").GetString(), policy.GetProperty("dataCollection").GetString(),
                policy.GetProperty("zdr").GetBoolean()));

            // Sparky has no data policy: its settings do not carry one.
            using var sparky = await admin.GetAsync(Url("Sparky"));
            Assert.Equal(JsonValueKind.Null, (await JsonAsync(sparky)).GetProperty("dataPolicy").ValueKind);
        }
        finally
        {
            using var latest = await admin.GetAsync(Url("OpenRouter"));
            using var cleanup = await SendAsync(admin, HttpMethod.Delete, Url("OpenRouter"), null, latest.Headers.ETag!.Tag, csrf);
            Assert.Equal(HttpStatusCode.OK, cleanup.StatusCode);
        }
    }

    [PostgresFact]
    public async Task A_data_policy_change_bumps_the_job_fence_is_audited_and_a_reset_returns_to_protected()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var protector = scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>();
        var deployment = OpenRouterTests.Deployment([.. AiProviderSettingsTests.SparkyBase, ("Ai:OpenRouter:ApiKey", "deploy-key-not-real")]);
        var settings = new AiProviderSettings(deployment, null, protector);
        settings.Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());
        var log = new CaptureLogger<AiProviderSettingsStore>();
        var store = new AiProviderSettingsStore(db, settings, protector, TimeProvider.System, log);
        var router = new AiProviderRouter(deployment, new FakeAiProvider(), null, null, settings);
        var configuration = new AiConfigurationStore(null!, router, new OpenRouterTests.ManualClock());
        var pin = new AiModelPin(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/x", "acme/x", true, "v");
        try
        {
            Task<AiProviderSettingsView> Save(AiDataMode? mode, bool acknowledged)
                => store.SaveAsync(AiProviderKind.OpenRouter, new AiProviderSettingsChange(AiProviderUrl.OpenRouterDefault, true, AiApiKeyAction.Keep, null,
                    mode, acknowledged), store.Get(AiProviderKind.OpenRouter).Version, account.Id, stamp, default);
            async Task<string?> CodeOf(Func<Task> action) => (await Assert.ThrowsAsync<AiConfigurationException>(action)).Code;

            var protectedSave = await Save(null, false);
            Assert.Equal((AiDataMode.Protected, AiSettingsSource.Database), (protectedSave.DataMode, protectedSave.DataModeSource));
            // A job pinned now carries this settings version.
            var snapshot = $"ai-{Guid.NewGuid():N}.o{protectedSave.Version}";
            Assert.True(configuration.ProviderSettingsCurrent(snapshot, pin));

            Assert.Equal("data_mode_ack_required", await CodeOf(() => Save(AiDataMode.Permissive, false)));
            Assert.Equal(AiDataMode.Protected, store.Get(AiProviderKind.OpenRouter).DataMode);
            Assert.True(configuration.ProviderSettingsCurrent(snapshot, pin));

            var relaxed = await Save(AiDataMode.Permissive, true);
            Assert.Equal((AiDataMode.Permissive, protectedSave.Version + 1), (relaxed.DataMode, relaxed.Version));
            // The change is fenced: the queued job pinned with the protected policy is refused instead of being sent with the other one.
            Assert.False(configuration.ProviderSettingsCurrent(snapshot, pin));
            Assert.True(configuration.ProviderSettingsCurrent($"ai-{Guid.NewGuid():N}.o{relaxed.Version}", pin));
            Assert.Equal(AiDataMode.Permissive, settings.Connection(AiProviderKind.OpenRouter)!.DataMode);

            // The mode survives a save that does not mention it, and tightening needs no acknowledgement.
            Assert.Equal(AiDataMode.Permissive, (await Save(null, false)).DataMode);
            var tightened = await Save(AiDataMode.Protected, false);
            Assert.Equal(AiDataMode.Protected, tightened.DataMode);
            var again = await Save(AiDataMode.Permissive, true);

            // A reset drops back to the protected default whatever the stored mode was.
            var reset = await store.ResetAsync(AiProviderKind.OpenRouter, again.Version, account.Id, stamp, default);
            Assert.Equal((AiDataMode.Protected, AiSettingsSource.Default, again.Version + 1), (reset.DataMode, reset.DataModeSource, reset.Version));
            var tombstone = await db.Set<AiProviderSettingsRow>().AsNoTracking().SingleAsync(row => row.Provider == "OpenRouter");
            Assert.Equal((false, "protected"), (tombstone.Overridden, tombstone.DataMode));

            // Sparky has no data policy: a save carrying one is refused before anything is stored.
            Assert.Equal("data_mode_not_supported", await CodeOf(() => store.SaveAsync(AiProviderKind.Sparky,
                new AiProviderSettingsChange("https://sparky.example.test/v1", true, AiApiKeyAction.Keep, null, AiDataMode.Protected),
                store.Get(AiProviderKind.Sparky).Version, account.Id, stamp, default)));

            // Audit: who, when, which provider and the move between policies; the relaxation is a warning-level event; no key.
            var lines = log.Lines.ToArray();
            Assert.DoesNotContain(lines, line => line.Contains("deploy-key", StringComparison.Ordinal));
            var changes = lines.Where(line => line.Contains("data policy changed", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, changes.Length);
            Assert.All(changes, line => Assert.Contains(account.Id.ToString(), line, StringComparison.Ordinal));
            Assert.Contains(changes, line => line.Contains("protected -> permissive", StringComparison.Ordinal) &&
                                             line.Contains("data_collection allow", StringComparison.Ordinal) && line.Contains("zdr False", StringComparison.Ordinal));
            Assert.Contains(changes, line => line.Contains("permissive -> protected", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.Contains("reset", StringComparison.OrdinalIgnoreCase) &&
                                           line.Contains("permissive -> protected", StringComparison.Ordinal));
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var row in await db.Set<AiProviderSettingsRow>().Where(item => item.Overridden).ToListAsync())
            {
                row.Overridden = false;
                row.BaseUrl = null;
                row.ApiKeyProtected = null;
                row.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
                row.DataMode = AiDataModes.ProtectedName;
                row.Enabled = false;
                row.Version++;
            }
            await db.SaveChangesAsync();
            await ResyncHostAsync(db);
        }
    }

    [PostgresFact]
    public async Task The_schema_defaults_to_protected_and_only_openrouter_can_leave_it()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        // Existing rows (and an insert that says nothing) are protected: the migration default is the safe one.
        var columnDefault = await db.Database.SqlQuery<string>($"""
            SELECT column_default AS "Value" FROM information_schema.columns
            WHERE table_schema = 'processing' AND table_name = 'ai_provider_settings' AND column_name = 'data_mode'
            """).SingleAsync();
        Assert.Contains("'protected'", columnDefault, StringComparison.Ordinal);

        var account = await CreateAdminAsync();
        foreach (var (provider, mode) in new[] { ("Sparky", "permissive"), ("OpenRouter", "allow"), ("OpenRouter", "Permissive") })
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO processing.ai_provider_settings (provider, overridden, base_url, enabled, api_key_mode, data_mode, version, updated_by, updated_at)
                VALUES ({provider}, true, 'https://x.example.test/v1', false, 'none', {mode}, 1, {account.Id}, now())
                ON CONFLICT (provider) DO UPDATE SET data_mode = EXCLUDED.data_mode
                """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            await transaction.RollbackAsync();
        }
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO processing.ai_usage_calls (id, operation_kind, operation_id, contract_version, specialist, provider, requested_model,
                    cost_status, provider_outcome, data_policy, started_at)
                VALUES ({Guid.NewGuid()}, 'Direct', {Guid.NewGuid()}, 'v', 'ReceiptExtractor', 'OpenRouter', 'a/b', 'Unknown', 'Failed', 'maybe', now())
                """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            await transaction.RollbackAsync();
        }
    }

    // ---------------------------------------------------------------- OR11-fix: commit, apply and ledger of the data policy

    [PostgresFact]
    public async Task A_committed_policy_change_is_applied_even_when_the_request_is_cancelled_or_fails_after_the_commit()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var protector = scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>();
        var settingsLog = new CaptureLogger<AiProviderSettings>();
        // Like the host's: an expired or missing cached view is read again from the database.
        var settings = new AiProviderSettings(OpenRouterTests.Deployment(CloudConfig), factory.Services.GetRequiredService<IServiceScopeFactory>(),
            protector, settingsLog);
        var afterCommit = new AfterCommit();
        await using var db = new BasketDbContext(new DbContextOptionsBuilder<BasketDbContext>()
            .UseNpgsql(factory.Connection!, postgres => postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public"))
            .AddInterceptors(afterCommit).Options);
        var log = new CaptureLogger<AiProviderSettingsStore>();
        var store = new AiProviderSettingsStore(db, settings, protector, TimeProvider.System, log);
        var chat = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, AiProviderSettingsTests.ChatReply));
        var provider = new OpenRouterProvider(new HttpClient(chat), () => settings.Connection(AiProviderKind.OpenRouter));
        Task<AiProviderSettingsView> Save(AiDataMode mode, CancellationToken token = default)
            => store.SaveAsync(AiProviderKind.OpenRouter, new AiProviderSettingsChange(AiProviderUrl.OpenRouterDefault, true, AiApiKeyAction.Keep,
                null, mode, mode == AiDataMode.Permissive), store.Get(AiProviderKind.OpenRouter).Version, account.Id, stamp, token);
        async Task<long> StoredVersionAsync()
        {
            await using var read = factory.Services.CreateAsyncScope();
            return (await read.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiProviderSettingsRow>().AsNoTracking()
                .SingleAsync(row => row.Provider == "OpenRouter")).Version;
        }
        try
        {
            var relaxed = await Save(AiDataMode.Permissive);
            Assert.Equal(AiDataMode.Permissive, settings.Connection(AiProviderKind.OpenRouter)!.DataMode);

            // The administrator tightens the policy and the request is aborted right after the commit (tab closed, network lost).
            using var abort = new CancellationTokenSource();
            afterCommit.Committed = abort.Cancel;
            var tightened = await Save(AiDataMode.Protected, abort.Token);
            Assert.True(abort.IsCancellationRequested);
            Assert.Equal((AiDataMode.Protected, relaxed.Version + 1), (tightened.DataMode, tightened.Version));
            // The running process holds what was committed: GET shows the new version and the next call is sent protected.
            Assert.Equal(await StoredVersionAsync(), store.Get(AiProviderKind.OpenRouter).Version);
            var connection = settings.Connection(AiProviderKind.OpenRouter)!;
            Assert.Equal((AiDataMode.Protected, tightened.Version), (connection.DataMode, connection.Version));
            Assert.Null((await provider.InvokeAsync(AiProviderSettingsTests.ProductRequest("acme/text-model"), default)).Failure);
            using (var sent = JsonDocument.Parse(chat.Requests.Single().Body))
            {
                var policy = sent.RootElement.GetProperty("provider");
                Assert.Equal(("deny", true), (policy.GetProperty("data_collection").GetString(), policy.GetProperty("zdr").GetBoolean()));
            }
            Assert.Contains(log.Lines, line => line.Contains("data policy changed", StringComparison.Ordinal) &&
                                               line.Contains("permissive -> protected", StringComparison.Ordinal));

            // The commit itself reports a failure: the outcome is unknown, so it is logged and the cached view is read again from the
            // database, which holds the change.
            afterCommit.Committed = () => throw new InvalidOperationException("connection lost after the commit");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(AiDataMode.Permissive));
            var stored = await StoredVersionAsync();
            Assert.Equal(tightened.Version + 1, stored);
            connection = settings.Connection(AiProviderKind.OpenRouter)!;
            Assert.Equal((AiDataMode.Permissive, stored), (connection.DataMode, connection.Version));
            Assert.Equal(stored, store.Get(AiProviderKind.OpenRouter).Version);
            Assert.Contains(log.Lines, line => line.Contains("unknown outcome", StringComparison.Ordinal) &&
                                               line.Contains("protected -> permissive", StringComparison.Ordinal));
            // A load from the database that finds the permissive policy says so as a warning (also at every start).
            Assert.Contains(settingsLog.Lines, line => line.Contains("data policy in force", StringComparison.Ordinal) &&
                                                       line.Contains("is permissive", StringComparison.Ordinal));
        }
        finally
        {
            await ResetOverridesAsync();
        }
    }

    [PostgresFact]
    public async Task Pinned_jobs_are_fenced_across_a_mode_change_and_the_ledger_keeps_the_policy_of_a_call_cut_by_the_job_deadline()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var protector = scope.ServiceProvider.GetRequiredService<AiProviderKeyProtector>();
        var clock = new OpenRouterTests.ManualClock();
        var deployment = OpenRouterTests.Deployment(CloudConfig);
        var settings = new AiProviderSettings(deployment, null, protector);
        settings.Apply(await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync());
        var providerSettings = new AiProviderSettingsStore(db, settings, protector, TimeProvider.System, NullLogger<AiProviderSettingsStore>.Instance);
        var chat = new GatedChat();
        var catalog = new OpenRouterCatalog(new HttpClient(new OpenRouterTests.StubHandler(_ =>
            OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson))), "k-not-real", clock);
        // The real router and provider: the policy and the fence come from the settings the store applies.
        var router = new AiProviderRouter(deployment, new FakeAiProvider(),
            new OpenRouterProvider(new HttpClient(chat), () => settings.Connection(AiProviderKind.OpenRouter), catalog.SupportsTemperature), catalog, settings);
        var store = new AiConfigurationStore(db, router, clock);
        var fakeOnly = new AiConfigurationStore(db, new AiProviderRouter(OpenRouterTests.Deployment(), new FakeAiProvider(), (TimeProvider?)null, null), clock);
        var harness = new AiHarness(router, NullLogger<AiHarness>.Instance, store, null, clock, factory.Services.GetRequiredService<AiUsageRecorder>());
        var input = new AiInput("synthetic", [], new HashSet<string>(), new HashSet<string>());
        async Task RestoreAsync()
        {
            foreach (var specialist in Enum.GetValues<AiSpecialist>())
                await fakeOnly.SaveAsync(specialist, null, "fake-v1", (await fakeOnly.GetAsync(default)).Version, account.Id, stamp, default);
        }
        Task<AiProviderSettingsView> SaveMode(AiDataMode mode)
            => providerSettings.SaveAsync(AiProviderKind.OpenRouter, new AiProviderSettingsChange(AiProviderUrl.OpenRouterDefault, true,
                AiApiKeyAction.Keep, null, mode, mode == AiDataMode.Permissive), providerSettings.Get(AiProviderKind.OpenRouter).Version, account.Id, stamp, default);
        async Task<(AiResult<AiProductResolution> Result, AiUsageCall? Row)> RunAsync(string snapshot, TimeSpan deadline)
        {
            var operation = Guid.NewGuid();
            var result = await harness.RunReservedAsync(AiContracts.Products, snapshot, operation, clock.GetUtcNow().Add(deadline), input,
                _ => Task.FromResult(true), default);
            await using var read = factory.Services.CreateAsyncScope();
            return (result, await read.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiUsageCall>().AsNoTracking()
                .SingleOrDefaultAsync(row => row.OperationId == operation));
        }
        Task<string> PinAsync() => store.PinCurrentAsync([AiSpecialist.ProductResolver], default);

        try
        {
            await RestoreAsync();
            await SaveMode(AiDataMode.Protected);
            await store.SaveAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/text-model:free",
                (await store.GetAsync(default)).Version, account.Id, stamp, default);

            // Pinned under the protected policy, then relaxed: the job is refused before anything is built or sent.
            var pinnedProtected = await PinAsync();
            await SaveMode(AiDataMode.Permissive);
            var (refused, refusedRow) = await RunAsync(pinnedProtected, TimeSpan.FromMinutes(5));
            Assert.Equal((AiFailureCode.Unavailable, "provider_settings_changed"), (refused.Failure?.Code, refused.Failure?.Detail));
            Assert.Null(refusedRow);
            Assert.Empty(chat.Bodies);

            // Pinned after the change: sent with the permissive policy, with fallbacks still off, and the ledger records it.
            var pinnedPermissive = await PinAsync();
            var (sent, sentRow) = await RunAsync(pinnedPermissive, TimeSpan.FromMinutes(5));
            Assert.NotNull(sent.Value);
            using (var body = JsonDocument.Parse(Assert.Single(chat.Bodies)))
            {
                var policy = body.RootElement.GetProperty("provider");
                Assert.Equal(("allow", false, false, true), (policy.GetProperty("data_collection").GetString(), policy.GetProperty("zdr").GetBoolean(),
                    policy.GetProperty("allow_fallbacks").GetBoolean(), policy.GetProperty("require_parameters").GetBoolean()));
            }
            Assert.Equal("permissive", sentRow!.DataPolicy);

            // The provider holds the request past the job deadline: the harness cuts it and no result comes back, yet the request
            // (and its photos, for a vision call) did leave with the permissive policy, and the ledger says so.
            chat.Block = true;
            var (cut, cutRow) = await RunAsync(pinnedPermissive, TimeSpan.FromSeconds(1));
            Assert.Equal(AiFailureCode.Timeout, cut.Failure?.Code);
            Assert.Equal(2, chat.Bodies.Count);
            Assert.Equal((AiProviderOutcome.Unknown, AiCostStatus.Unknown, "Timeout", "permissive"),
                (cutRow!.ProviderOutcome, cutRow.CostStatus, cutRow.ErrorCode, cutRow.DataPolicy));
            chat.Block = false;

            // Back to protected: the permissive pin is refused in turn, a new one is sent and recorded protected.
            await SaveMode(AiDataMode.Protected);
            Assert.Equal("provider_settings_changed", (await RunAsync(pinnedPermissive, TimeSpan.FromMinutes(5))).Result.Failure?.Detail);
            Assert.Equal(2, chat.Bodies.Count);
            var (tightened, tightenedRow) = await RunAsync(await PinAsync(), TimeSpan.FromMinutes(5));
            Assert.NotNull(tightened.Value);
            Assert.Equal("protected", tightenedRow!.DataPolicy);
            using (var body = JsonDocument.Parse(chat.Bodies[^1]))
                Assert.Equal("deny", body.RootElement.GetProperty("provider").GetProperty("data_collection").GetString());
        }
        finally
        {
            await RestoreAsync();
            await ResetOverridesAsync();
        }
    }

    /// <summary>Drops every override left by a test (tombstone, protected) and resynchronizes the host.</summary>
    private async Task ResetOverridesAsync()
    {
        await using var cleanup = factory.Services.CreateAsyncScope();
        var db = cleanup.ServiceProvider.GetRequiredService<BasketDbContext>();
        foreach (var row in await db.Set<AiProviderSettingsRow>().Where(item => item.Overridden).ToListAsync())
        {
            row.Overridden = false;
            row.BaseUrl = null;
            row.ApiKeyProtected = null;
            row.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
            row.DataMode = AiDataModes.ProtectedName;
            row.Enabled = false;
            row.Version++;
        }
        await db.SaveChangesAsync();
        await ResyncHostAsync(db);
    }

    /// <summary>Runs an action once, right after the database confirmed a commit (before EF returns to the caller).</summary>
    private sealed class AfterCommit : DbTransactionInterceptor
    {
        public Action? Committed { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            var action = Committed;
            Committed = null;
            action?.Invoke();
            return Task.CompletedTask;
        }
    }

    /// <summary>OpenRouter chat stub that records each body and, when blocked, holds the request until the caller gives up.</summary>
    private sealed class GatedChat : HttpMessageHandler
    {
        private readonly List<string> bodies = [];
        public bool Block { get; set; }
        public IReadOnlyList<string> Bodies { get { lock (bodies) return [.. bodies]; } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (bodies) bodies.Add(body);
            if (Block) await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            return OpenRouterTests.Json(HttpStatusCode.OK, AiProviderSettingsTests.ChatReply);
        }
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception));
    }
}
