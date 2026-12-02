using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.NutritionExtraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Quartz;

namespace bBasket.Infrastructure.Processing;

internal static class ProcessingRegistration
{
    public static void AddReceiptProcessing(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("Processing:Enabled"))
        {
            return;
        }

        var connection = configuration.GetConnectionString(BasketDbContext.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new InvalidOperationException("Receipt processing requires a PostgreSQL connection.");
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IReceiptProcessingStage, StubReceiptProcessingStage>();
        services.AddScoped<ReceiptProcessingQueue>();
        services.AddSingleton<ProcessingJobDispatcher>();
        services.AddSingleton<ProcessingJobStore>();
        services.AddSingleton<NutritionJobStore>();
        services.AddSingleton<NutritionJobDispatcher>();
        services.AddScoped<NutritionExtractionStage>();
        services.AddQuartz(quartz =>
        {
            quartz.UseDefaultThreadPool(pool => pool.MaxConcurrency = 1);
            quartz.UsePersistentStore(store =>
            {
                store.UsePostgres(connection);
                store.ConfigureStore(settings =>
                {
                    settings.StoreJobDataAsStrings = true;
                    settings.TablePrefix = "quartz.qrtz_";
                    settings.MisfireThreshold = TimeSpan.FromSeconds(60);
                });
            });

            quartz.AddJob<ProcessingReconciliationQuartzJob>(job => job
                .WithIdentity(ProcessingJobDispatcher.ReconciliationKey).StoreDurably());
            quartz.AddTrigger(trigger => trigger
                .WithIdentity("reconcile-periodic", "processing-maintenance")
                .ForJob(ProcessingJobDispatcher.ReconciliationKey)
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(1)).RepeatForever()
                    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithRemainingCount)));
            quartz.AddJob<AiUsageReconciliationQuartzJob>(job => job
                .WithIdentity(AiUsageReconciliationQuartzJob.Key).StoreDurably());
            quartz.AddTrigger(trigger => trigger
                .WithIdentity("ai-usage-reconcile-periodic", "processing-maintenance")
                .ForJob(AiUsageReconciliationQuartzJob.Key)
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(5)).RepeatForever()
                    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithRemainingCount)));
        });
        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
        services.AddHostedService<StartupProcessingReconciliation>();
        services.AddHealthChecks().AddCheck<ProcessingReadinessCheck>("processing", tags: ["ready"]);
    }
}

internal sealed class StartupProcessingReconciliation(ISchedulerFactory factory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scheduler = await factory.GetScheduler(stoppingToken);
        await scheduler.TriggerJob(ProcessingJobDispatcher.ReconciliationKey, cancellationToken: stoppingToken);
    }
}

internal sealed class ProcessingReadinessCheck(ISchedulerFactory factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var scheduler = await factory.GetScheduler(cancellationToken);
        return await scheduler.GetStatus(cancellationToken) == SchedulerStatus.Running
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
    }
}
