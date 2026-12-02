using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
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
        services.AddSingleton(provider => new AiProviderRouter(provider.GetRequiredService<AiDeployment>(),
            provider.GetRequiredService<FakeAiProvider>(), provider.GetRequiredService<TimeProvider>()));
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
        services.TryAddSingleton<IAiGenerationCostLookup>(provider =>
        {
            var deployment = provider.GetRequiredService<AiDeployment>();
            if (!deployment.OpenRouterEnabled) return new NoopAiGenerationCostLookup();
            // Own transport like the chat and catalog ones: fixed public endpoint, verified TLS, no redirects, no proxy, bounded body.
            var client = new HttpClient(new BoundedAiResponseHandler(
                new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }, 256 * 1024)) { Timeout = TimeSpan.FromSeconds(20) };
            return new OpenRouterGenerationLookup(client, deployment.OpenRouterKey!);
        });
    }

    internal static void ConfigureAiModels(this ModelBuilder model)
    {
        AiUsageModel.Configure(model);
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

internal sealed class AiProviderRouter : IAiProvider, IDisposable
{
    private readonly AiDeployment deployment;
    private readonly FakeAiProvider fake;
    private readonly HttpClient? transport;
    private readonly OpenAiCompatibleProvider? sparky;
    private readonly List<HttpClient> openRouterTransports = [];
    private readonly OpenRouterProvider? openRouter;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<AiProviderKind, string> discoveryErrors = new();

    public AiProviderRouter(AiDeployment deployment, FakeAiProvider fake, TimeProvider? clock = null)
    {
        this.deployment = deployment;
        this.fake = fake;
        if (deployment.Endpoint is not null)
        {
            HttpMessageHandler socket = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = AiDeployment.ConnectPrivateAsync
            };
            if (deployment.DisableThinking) socket = new DisableThinkingHandler(socket);
            transport = new HttpClient(new BoundedAiResponseHandler(socket)) { Timeout = AiHarness.ProviderTimeout + TimeSpan.FromSeconds(15) };
            sparky = OpenAiCompatibleProvider.Create(deployment.Endpoint, deployment.Key!, transport);
        }
        if (deployment.OpenRouterEnabled)
        {
            // Own transports: fixed public endpoint over verified TLS, no redirects, no implicit proxy, bounded bodies. They
            // never share the private-address connect callback or the Sparky chat-template handler.
            var chat = CreateOpenRouterTransport(1024 * 1024, AiHarness.ProviderTimeout + TimeSpan.FromSeconds(15));
            var models = CreateOpenRouterTransport(16 * 1024 * 1024, TimeSpan.FromSeconds(30));
            OpenRouterCatalog = new OpenRouterCatalog(models, deployment.OpenRouterKey!, clock ?? TimeProvider.System);
            openRouter = new OpenRouterProvider(chat, deployment.OpenRouterKey!, OpenRouterCatalog.SupportsTemperature);
        }
    }

    /// <summary>Test seam: routes OpenRouter through caller-provided components instead of the real transports.</summary>
    internal AiProviderRouter(AiDeployment deployment, FakeAiProvider fake, OpenRouterProvider? openRouter, OpenRouterCatalog? catalog)
    {
        this.deployment = deployment;
        this.fake = fake;
        this.openRouter = openRouter;
        OpenRouterCatalog = catalog;
    }

    private HttpClient CreateOpenRouterTransport(long maxBytes, TimeSpan timeout)
    {
        var client = new HttpClient(new BoundedAiResponseHandler(
            new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }, maxBytes)) { Timeout = timeout };
        openRouterTransports.Add(client);
        return client;
    }

    /// <summary>Provider of legacy default profiles and of legacy selections without a provider. Not used for routing.</summary>
    public AiProviderKind DefaultKind => deployment.DefaultKind;
    public IReadOnlyList<AiModelDefinition> Models => deployment.Models;
    public OpenRouterCatalog? OpenRouterCatalog { get; }
    public bool IsAvailable(AiProviderKind kind) => deployment.IsAvailable(kind);
    /// <summary>The provider that owns the server allowlist <see cref="Models"/>; null in a cloud-only install.</summary>
    public AiProviderKind? LocalKind => deployment.LocalKind;

    /// <summary>Last discovery failure of a provider (sanitized code), kept so one provider's outage is reported on its own.</summary>
    public string? DiscoveryError(AiProviderKind kind) => discoveryErrors.TryGetValue(kind, out var code) ? code : null;
    public void RecordDiscovery(AiProviderKind kind, string? error)
    {
        if (error is null) discoveryErrors.TryRemove(kind, out _);
        else discoveryErrors[kind] = error;
    }

    /// <summary>Allowlisted models of the local provider (Fake/Sparky) that the server currently exposes.</summary>
    public async Task<AiModelDefinition[]> DiscoverAvailableAsync(CancellationToken cancellationToken)
    {
        if (sparky is null) return Models.ToArray();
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
                if (sparky is null || !Models.Any(model => model.Supports(request.Pin.Specialist) &&
                        model.Pin(request.Pin.Specialist, AiProviderKind.Sparky) == request.Pin))
                {
                    return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable)));
                }
                return sparky.InvokeAsync(request, cancellationToken);
            case AiProviderKind.OpenRouter:
                if (openRouter is null || !deployment.OpenRouterEnabled || request.Pin.Model != request.Pin.ServerModelId ||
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
        transport?.Dispose();
        foreach (var client in openRouterTransports) client.Dispose();
    }
}
