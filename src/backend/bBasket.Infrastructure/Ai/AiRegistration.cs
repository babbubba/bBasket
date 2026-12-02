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
        services.AddSingleton<AiProviderRouter>();
        services.AddScoped(provider => new AiConfigurationStore(provider.GetRequiredService<BasketDbContext>(),
            provider.GetRequiredService<AiProviderRouter>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ProcessingJobStore>();
        services.AddScoped(provider => new AiHarness(provider.GetRequiredService<AiProviderRouter>(),
            provider.GetRequiredService<ILogger<AiHarness>>(), provider.GetRequiredService<AiConfigurationStore>(),
            provider.GetRequiredService<ProcessingJobStore>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<AiUsageRecorder>()));
        services.AddSingleton<AiUsageRecorder>();
        services.TryAddSingleton<IAiGenerationCostLookup, NoopAiGenerationCostLookup>();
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

    public AiProviderRouter(AiDeployment deployment, FakeAiProvider fake)
    {
        this.deployment = deployment;
        this.fake = fake;
        if (deployment.Endpoint is null) return;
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

    public AiProviderKind Kind => deployment.Kind;
    public IReadOnlyList<AiModelDefinition> Models => deployment.Models;

    public async Task<AiModelDefinition[]> DiscoverAvailableAsync(CancellationToken cancellationToken)
    {
        if (sparky is null) return Models.ToArray();
        var modelIds = await sparky.DiscoverAsync(cancellationToken);
        return Models.Where(model => modelIds.Contains(model.ServerModel)).ToArray();
    }

    public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
    {
        if (request.Pin.Provider == AiProviderKind.Fake)
        {
            // Only explicitly pinned fake jobs use the fake provider, including after a runtime mode change.
            return fake.InvokeAsync(request, cancellationToken);
        }
        if (sparky is null || !Models.Any(model => model.Supports(request.Pin.Specialist) &&
                model.Pin(request.Pin.Specialist, AiProviderKind.Sparky) == request.Pin))
        {
            return Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable)));
        }
        return sparky.InvokeAsync(request, cancellationToken);
    }

    public void Dispose() => transport?.Dispose();
}
