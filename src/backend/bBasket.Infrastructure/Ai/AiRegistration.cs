using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Ai;

public static class AiRegistration
{
    public static void AddAiHarness(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new AiDeployment(configuration));
        services.AddSingleton<FakeAiProvider>();
        // Admin-panel settings of the providers (ADR-34): URL and key protected with the application key ring.
        services.AddSingleton(provider => new AiProviderKeyProtector(provider.GetRequiredService<IDataProtectionProvider>()));
        services.AddSingleton(provider => new AiProviderSettings(provider.GetRequiredService<AiDeployment>(),
            provider.GetRequiredService<IServiceScopeFactory>(), provider.GetRequiredService<AiProviderKeyProtector>(),
            provider.GetRequiredService<ILogger<AiProviderSettings>>()));
        services.AddHostedService(provider => new AiDataPolicyStartupCheck(provider.GetRequiredService<AiProviderSettings>()));
        services.AddSingleton(provider => new AiProviderRouter(provider.GetRequiredService<AiDeployment>(),
            provider.GetRequiredService<FakeAiProvider>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<AiProviderSettings>(), provider.GetRequiredService<ILogger<OpenRouterProvider>>()));
        services.AddScoped(provider => new AiProviderSettingsStore(provider.GetRequiredService<BasketDbContext>(),
            provider.GetRequiredService<AiProviderSettings>(), provider.GetRequiredService<AiProviderKeyProtector>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<AiProviderSettingsStore>>()));
        services.AddSingleton(provider => new AiProviderConnectionTester(provider.GetRequiredService<AiProviderSettings>(),
            AiProviderTransports.ForConnectionTest(provider.GetRequiredService<AiDeployment>()), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<AiProviderConnectionTester>>()));
        services.AddScoped(provider => new AiConfigurationStore(provider.GetRequiredService<BasketDbContext>(),
            provider.GetRequiredService<AiProviderRouter>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ProcessingJobStore>();
        services.AddScoped(provider => new AiHarness(provider.GetRequiredService<AiProviderRouter>(),
            provider.GetRequiredService<ILogger<AiHarness>>(), provider.GetRequiredService<AiConfigurationStore>(),
            provider.GetRequiredService<ProcessingJobStore>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<AiUsageRecorder>()));
        services.AddSingleton<AiUsageRecorder>();
        services.AddSingleton<AiProbeThrottle>();
        services.AddScoped(provider => new AiModelProbe(provider.GetRequiredService<AiConfigurationStore>(),
            provider.GetRequiredService<AiProviderRouter>(), provider.GetRequiredService<AiUsageRecorder>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<AiProbeThrottle>(),
            provider.GetRequiredService<ILogger<AiModelProbe>>()));
        services.AddScoped(provider => new AiContractVerification(provider.GetRequiredService<AiConfigurationStore>(),
            provider.GetRequiredService<AiProviderRouter>(), provider.GetRequiredService<AiUsageRecorder>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<AiProbeThrottle>(),
            provider.GetRequiredService<ILogger<AiContractVerification>>()));
        // Always the real lookup: it reads the current settings at every call and reports Available=false while OpenRouter is
        // disabled or has no key (ADR-34). Own transport like the chat and catalog ones: verified TLS, public addresses only,
        // no redirects, no proxy, bounded body.
        services.TryAddSingleton<IAiGenerationCostLookup>(provider =>
        {
            var settings = provider.GetRequiredService<AiProviderSettings>();
            var client = new HttpClient(new BoundedAiResponseHandler(AiProviderTransports.OpenRouterHandler(), 256 * 1024))
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            return new OpenRouterGenerationLookup(client, () => settings.Connection(AiProviderKind.OpenRouter));
        });
    }

    internal static void ConfigureAiModels(this ModelBuilder model)
    {
        AiUsageModel.Configure(model);
        model.Entity<AiProviderSettingsRow>(row =>
        {
            row.ToTable("ai_provider_settings", "processing", table =>
            {
                table.HasCheckConstraint("ck_ai_provider_settings_provider", "provider IN ('OpenRouter', 'Sparky')");
                table.HasCheckConstraint("ck_ai_provider_settings_key_mode", "api_key_mode IN ('deployment', 'database', 'none')");
                table.HasCheckConstraint("ck_ai_provider_settings_key", "(api_key_mode = 'database') = (api_key_protected IS NOT NULL)");
                table.HasCheckConstraint("ck_ai_provider_settings_override", "overridden = (base_url IS NOT NULL)");
                table.HasCheckConstraint("ck_ai_provider_settings_version", "version > 0");
                // ADR-35: only OpenRouter may leave the protected default.
                table.HasCheckConstraint("ck_ai_provider_settings_data_mode",
                    "data_mode IN ('protected', 'permissive') AND (data_mode = 'protected' OR provider = 'OpenRouter')");
            });
            row.Property(item => item.DataMode).HasMaxLength(16).HasDefaultValue(AiDataModes.ProtectedName);
            row.HasKey(item => item.Provider);
            row.Property(item => item.Provider).HasMaxLength(16);
            row.Property(item => item.BaseUrl).HasMaxLength(AiProviderUrl.MaxLength);
            row.Property(item => item.ApiKeyMode).HasMaxLength(16);
            row.Property(item => item.ApiKeyProtected).HasMaxLength(2048);
            row.Property(item => item.Version).IsConcurrencyToken();
            row.HasOne<BasketUser>().WithMany().HasForeignKey(item => item.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AiConfigurationRevision>(revision =>
        {
            revision.ToTable("ai_configuration_revisions", "processing", table =>
                table.HasCheckConstraint("ck_ai_config_version", "version > 0"));
            revision.HasIndex(row => row.Version).IsUnique();
            revision.Property(row => row.ProfilesJson).HasColumnType("jsonb");
            revision.HasOne<BasketUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>Transports of the providers (ADR-34): no redirects, no implicit proxy, and a connect callback that fixes the address class.</summary>
internal static class AiProviderTransports
{
    /// <summary>OpenRouter: the admin-chosen URL may only resolve to public addresses (the key never goes to the LAN or metadata endpoints).</summary>
    public static SocketsHttpHandler OpenRouterHandler()
        => new() { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = AiDeployment.ConnectPublicAsync };

    /// <summary>Sparky: private addresses only, as before.</summary>
    public static SocketsHttpHandler SparkyHandler(string? loopbackHost = null)
        => new() { AllowAutoRedirect = false, UseProxy = false, ConnectCallback = AiDeployment.PrivateConnector(loopbackHost).Invoke };

    /// <summary>Clients of the free connection test: headers only, short timeout, same address rules as the real traffic.</summary>
    public static Func<AiProviderKind, HttpClient> ForConnectionTest(AiDeployment deployment)
    {
        var openRouter = new Lazy<HttpClient>(() => new HttpClient(OpenRouterHandler()) { Timeout = TimeSpan.FromSeconds(15) });
        var sparky = new Lazy<HttpClient>(() => new HttpClient(SparkyHandler(deployment.Endpoint?.IdnHost)) { Timeout = TimeSpan.FromSeconds(15) });
        return kind => kind == AiProviderKind.OpenRouter ? openRouter.Value : sparky.Value;
    }
}

internal sealed class AiProviderRouter : IAiProvider, IDisposable
{
    private readonly AiDeployment deployment;
    private readonly FakeAiProvider fake;
    private readonly AiProviderSettings settings;
    private readonly HttpClient? sparkyTransport;
    private readonly List<HttpClient> openRouterTransports = [];
    private readonly OpenRouterProvider? openRouter;
    private readonly object sparkyGate = new();
    private (long Revision, OpenAiCompatibleProvider Provider)? sparkyCache;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<AiProviderKind, string> discoveryErrors = new();

    public AiProviderRouter(AiDeployment deployment, FakeAiProvider fake, TimeProvider? clock = null, AiProviderSettings? settings = null,
        ILogger<OpenRouterProvider>? openRouterLogger = null)
    {
        this.deployment = deployment;
        this.fake = fake;
        this.settings = settings ?? AiProviderSettings.ForDeployment(deployment);
        if (deployment.DefaultKind == AiProviderKind.Sparky)
        {
            // The URL and key are resolved per call from the current settings; only the transport is fixed here.
            HttpMessageHandler socket = AiProviderTransports.SparkyHandler(deployment.Endpoint?.IdnHost);
            if (deployment.DisableThinking) socket = new DisableThinkingHandler(socket);
            // llama.cpp may run without authentication: the SDK always wants a credential, so the placeholder it is given is
            // removed again before the request leaves (no Authorization header without a configured key).
            socket = new NoPlaceholderAuthHandler(socket);
            sparkyTransport = new HttpClient(new BoundedAiResponseHandler(socket)) { Timeout = AiHarness.ProviderTimeout + TimeSpan.FromSeconds(15) };
        }
        // Own transports: verified TLS, public addresses only, no redirects, no implicit proxy, bounded bodies. They never share
        // the private-address connect callback or the Sparky chat-template handler. Sockets are only opened when a call is made.
        var chat = CreateOpenRouterTransport(1024 * 1024, AiHarness.ProviderTimeout + TimeSpan.FromSeconds(15));
        var models = CreateOpenRouterTransport(16 * 1024 * 1024, TimeSpan.FromSeconds(30));
        Func<AiProviderConnection?> connection = () => this.settings.Connection(AiProviderKind.OpenRouter);
        OpenRouterCatalog = new OpenRouterCatalog(models, connection, clock ?? TimeProvider.System);
        openRouter = new OpenRouterProvider(chat, connection, OpenRouterCatalog.SupportsTemperature, openRouterLogger,
            OpenRouterCatalog.SupportsReasoning, OpenRouterCatalog.HasCompliantEndpointAsync);
        this.settings.Changed += OnSettingsChanged;
    }

    /// <summary>Test seam: routes OpenRouter through caller-provided components instead of the real transports.</summary>
    internal AiProviderRouter(AiDeployment deployment, FakeAiProvider fake, OpenRouterProvider? openRouter, OpenRouterCatalog? catalog,
        AiProviderSettings? settings = null)
    {
        this.deployment = deployment;
        this.fake = fake;
        this.settings = settings ?? AiProviderSettings.ForDeployment(deployment);
        this.openRouter = openRouter;
        OpenRouterCatalog = catalog;
    }

    private HttpClient CreateOpenRouterTransport(long maxBytes, TimeSpan timeout)
    {
        var client = new HttpClient(new BoundedAiResponseHandler(AiProviderTransports.OpenRouterHandler(), maxBytes)) { Timeout = timeout };
        openRouterTransports.Add(client);
        return client;
    }

    private void OnSettingsChanged(AiProviderKind kind)
    {
        // A new URL or key invalidates what was learned with the old one (the model list); the Sparky client is rebuilt by revision.
        if (kind == AiProviderKind.OpenRouter) OpenRouterCatalog?.Reset();
        discoveryErrors.TryRemove(kind, out _);
    }

    /// <summary>Provider of legacy default profiles and of legacy selections without a provider. Not used for routing.</summary>
    public AiProviderKind DefaultKind => deployment.DefaultKind;
    public IReadOnlyList<AiModelDefinition> Models => deployment.Models;
    public OpenRouterCatalog? OpenRouterCatalog { get; }
    public AiProviderSettings Settings => settings;
    public bool IsAvailable(AiProviderKind kind) => settings.IsAvailable(kind);
    /// <summary>The provider that owns the server allowlist <see cref="Models"/>; null in a cloud-only install.</summary>
    public AiProviderKind? LocalKind => deployment.LocalKind;

    /// <summary>Last discovery failure of a provider (sanitized code), kept so one provider's outage is reported on its own.</summary>
    public string? DiscoveryError(AiProviderKind kind) => discoveryErrors.TryGetValue(kind, out var code) ? code : null;
    public void RecordDiscovery(AiProviderKind kind, string? error)
    {
        if (error is null) discoveryErrors.TryRemove(kind, out _);
        else discoveryErrors[kind] = error;
    }

    /// <summary>The Sparky client for the current settings, rebuilt when they change; null when Sparky is not usable.</summary>
    private OpenAiCompatibleProvider? Sparky() => Sparky(out _);

    private OpenAiCompatibleProvider? Sparky(out long settingsVersion)
    {
        settingsVersion = 0;
        if (sparkyTransport is null || settings.Connection(AiProviderKind.Sparky) is not { } connection) return null;
        settingsVersion = connection.Version;
        lock (sparkyGate)
        {
            if (sparkyCache is { } cached && cached.Revision == connection.Revision) return cached.Provider;
            var created = OpenAiCompatibleProvider.Create(new Uri(connection.BaseUrl),
                connection.ApiKey ?? AiDeployment.SparkyNoAuthPlaceholder, sparkyTransport);
            sparkyCache = (connection.Revision, created);
            return created;
        }
    }

    /// <summary>Allowlisted models of the local provider (Fake/Sparky) that the server currently exposes.</summary>
    public async Task<AiModelDefinition[]> DiscoverAvailableAsync(CancellationToken cancellationToken)
    {
        if (deployment.DefaultKind != AiProviderKind.Sparky) return Models.ToArray();
        if (Sparky() is not { } sparky) return [];
        var modelIds = await sparky.DiscoverAsync(cancellationToken);
        return Models.Where(model => modelIds.Contains(model.ServerModel)).ToArray();
    }

    public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        // Strict dispatch by the provider of the pin: no global mode, no fallback between providers.
        switch (request.Pin.Provider)
        {
            case AiProviderKind.Fake:
                // Only explicitly pinned fake jobs use the fake provider, including after a runtime mode change.
                return fake.InvokeAsync(request, cancellationToken);
            case AiProviderKind.Sparky:
                // The allowlist defines the model; reasoning and budget are admin choices pinned on top of it (Sparky ignores reasoning).
                if (Sparky(out var sparkyVersion) is not { } sparky || !Models.Any(model => model.Supports(request.Pin.Specialist) &&
                        model.Pin(request.Pin.Specialist, AiProviderKind.Sparky) == (request.Pin with { Reasoning = null, MaxOutputTokens = null })))
                {
                    return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable)));
                }
                // Version fence on the client (URL and key) that is about to be used.
                if (request.SettingsVersion is { } pinnedVersion && pinnedVersion != sparkyVersion)
                {
                    return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Detail: AiHarness.SettingsChangedDetail)));
                }
                return sparky.InvokeAsync(request, cancellationToken);
            case AiProviderKind.OpenRouter:
                if (openRouter is null || !settings.IsAvailable(AiProviderKind.OpenRouter) || request.Pin.Model != request.Pin.ServerModelId ||
                    !OpenRouterCatalog.IsValidSlug(request.Pin.ServerModelId))
                {
                    return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable)));
                }
                return openRouter.InvokeAsync(request, cancellationToken);
            default:
                return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable)));
        }
    }

    public void Dispose()
    {
        settings.Changed -= OnSettingsChanged;
        sparkyTransport?.Dispose();
        foreach (var client in openRouterTransports) client.Dispose();
    }
}
