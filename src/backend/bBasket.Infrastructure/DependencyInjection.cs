using bBasket.Infrastructure.Classification;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace bBasket.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddScoped<WorkspaceScope>();
        services.AddDbContext<BasketDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString(BasketDbContext.ConnectionStringName), postgres =>
                postgres.SetPostgresVersion(18, 0)
                    .MigrationsHistoryTable("__ef_migrations_history", "public")));

        services.AddHealthChecks()
            .AddCheck<StartupReadinessCheck>("application", tags: ["ready"]);
        services.AddReceiptProcessing(configuration);
        services.AddScoped<IMerchandiseModelRunner, HarnessMerchandiseRunner>();
        services.AddScoped<IMerchandiseClassifier, MerchandiseClassifier>();
        services.AddScoped<IProductModelRunner, HarnessProductRunner>();
        services.AddScoped<IProductResolver, ProductResolver>();

        return services;
    }
}

internal sealed class StartupReadinessCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
        => Task.FromResult(HealthCheckResult.Healthy());
}
