using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Quartz;

namespace bBasket.Infrastructure.Diagnostics;

/// <summary>Deletes expired diagnostic artifacts: the stored object first, then its index row, in bounded batches.</summary>
public sealed class ExtractionDiagnosticsPurger(BasketDbContext db, IObjectStorage storage, TimeProvider clock,
    ILogger<ExtractionDiagnosticsPurger> logger)
{
    public const int BatchSize = 200;

    public const int MaxBatchesPerRun = 20;

    public async Task<int> PurgeAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var removed = 0;
        // A row whose object cannot be deleted is skipped for the rest of this run (and retried by the next one) instead of
        // blocking the head of the queue, so the TTL still holds for every other artifact.
        var skipped = new List<Guid>();
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            // The purge is a maintenance command over every workspace partition, like the storage sweep.
            var expired = await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().AsNoTracking()
                .Where(ExtractionDiagnosticArtifact.Expired(now)).Where(row => !skipped.Contains(row.Id))
                .OrderBy(row => row.ExpiresAt).ThenBy(row => row.Id).Take(BatchSize)
                .Select(row => new { row.Id, row.WorkspaceId, row.ObjectKey }).ToArrayAsync(ct);
            if (expired.Length == 0) break;
            var done = new List<Guid>(expired.Length);
            foreach (var row in expired)
            {
                try
                {
                    storage.Delete(new StoredObject(row.WorkspaceId, row.ObjectKey, Temporary: false));
                    done.Add(row.Id);
                }
                catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                {
                    // The object is already gone (or its workspace folder never existed): the retention goal is met, drop the row.
                    done.Add(row.Id);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ReceiptStorageException)
                {
                    // Kept for the next run; ids only.
                    skipped.Add(row.Id);
                    logger.LogWarning("Diagnostics artifact {ArtifactId} could not be deleted ({Type}); retried later.", row.Id,
                        exception.GetType().Name);
                }
            }

            if (done.Count > 0)
                removed += await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().Where(row => done.Contains(row.Id))
                    .ExecuteDeleteAsync(ct);
            if (expired.Length < BatchSize) break;
        }
        return removed;
    }
}

/// <summary>Periodic purge of expired diagnostics (Quartz is the scheduler; no other queue). Runs even when capture is disabled.</summary>
[DisallowConcurrentExecution]
internal sealed class ExtractionDiagnosticsPurgeQuartzJob(ExtractionDiagnosticsPurger purger,
    ILogger<ExtractionDiagnosticsPurgeQuartzJob> logger) : IJob
{
    public static readonly JobKey Key = new("extraction-diagnostics-purge", "processing-maintenance");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            var removed = await purger.PurgeAsync(cancellationToken);
            if (removed > 0) logger.LogInformation("Purged {Count} expired diagnostics artifact(s).", removed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Diagnostics purge failed ({Type}).", exception.GetType().Name);
        }
    }
}

public static class ExtractionDiagnosticsRegistration
{
    /// <summary>
    /// Registers the diagnostics options and the sink: the enabled storage sink only when the deploy configuration says so, otherwise
    /// the disabled one. The purge job is registered whenever receipt processing (Quartz) is on, so artifacts expire even after
    /// capture is switched off.
    /// </summary>
    public static IServiceCollection AddExtractionDiagnostics(this IServiceCollection services, IConfiguration? configuration)
    {
        var options = ExtractionDiagnosticsOptions.From(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        if (options.Enabled) services.Replace(ServiceDescriptor.Singleton<IExtractionDiagnostics, StorageExtractionDiagnostics>());
        else services.TryAddSingleton<IExtractionDiagnostics>(DisabledExtractionDiagnostics.Instance);
        services.TryAddScoped<ExtractionDiagnosticsPurger>();
        if (configuration?.GetValue<bool>("Processing:Enabled") == true) services.AddExtractionDiagnosticsPurgeJob();
        return services;
    }

    internal static void AddExtractionDiagnosticsPurgeJob(this IServiceCollection services)
        => services.AddQuartz(quartz =>
        {
            quartz.AddJob<ExtractionDiagnosticsPurgeQuartzJob>(job => job.WithIdentity(ExtractionDiagnosticsPurgeQuartzJob.Key).StoreDurably());
            quartz.AddTrigger(trigger => trigger
                .WithIdentity("extraction-diagnostics-purge-periodic", "processing-maintenance")
                .ForJob(ExtractionDiagnosticsPurgeQuartzJob.Key)
                .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromMinutes(15)).RepeatForever()
                    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithRemainingCount)));
        });
}
