using System.Globalization;
using Microsoft.Extensions.Logging;
using Quartz;

namespace bBasket.Infrastructure.Processing;

public sealed class ProcessingJobDispatcher(
    ISchedulerFactory schedulers, ProcessingJobStore jobs, ILogger<ProcessingJobDispatcher> logger)
{
    internal const string JobGroup = "processing";
    internal static readonly JobKey ReconciliationKey = new("reconcile", "processing-maintenance");

    internal async Task DispatchScopedAsync(Guid jobId, Guid? workspaceId, CancellationToken ct)
    {
        if (await jobs.FindDispatchAsync(jobId, workspaceId, ct) is { } dispatch)
        {
            try
            {
                await ScheduleAsync(await schedulers.GetScheduler(ct), dispatch, ct);
            }
            catch (SchedulerException)
            {
                logger.LogWarning("Processing dispatch deferred to reconciliation.");
            }
        }
    }

    internal async Task InterruptAsync(Guid jobId, CancellationToken ct)
    {
        try
        {
            var scheduler = await schedulers.GetScheduler(ct);
            await scheduler.Interrupt(Key(jobId), ct);
        }
        catch (SchedulerException)
        {
            logger.LogWarning("Processing interrupt unavailable after the cancellation was committed.");
        }
    }

    internal async Task ReconcileAsync(IScheduler scheduler, CancellationToken ct)
    {
        Guid? last = null;
        while (true)
        {
            var candidates = await jobs.ReconciliationPageAsync(last, ct);
            foreach (var dispatch in candidates)
            {
                if (dispatch.Status != ProcessingJobStatus.Running)
                {
                    await ScheduleAsync(scheduler, dispatch, ct);
                    continue;
                }

                // The single Quartz thread excludes a concurrent local processing handler.
                // Check both persisted trigger and firing state before fencing an orphan.
                var key = Key(dispatch.JobId);
                var triggers = await scheduler.QueryTriggers(new TriggerQuery { Job = key, Take = 1 }, ct);
                var firings = await scheduler.QueryFireInstances(new FireInstanceQuery { Job = key, State = null, Take = 1 }, ct);
                if (triggers.Items.Count == 0 && firings.Items.Count == 0)
                {
                    await jobs.FailOrphanAsync(dispatch, ct);
                }
            }

            if (candidates.Count < 64)
            {
                return;
            }
            last = candidates[^1].JobId;
        }
    }

    internal static ProcessingDispatch? FromQuartz(IJobExecutionContext context)
    {
        var key = context.Recovering ? context.RecoveringTriggerKey : context.Trigger.Key;
        if (key?.Group != JobGroup)
        {
            return null;
        }

        var parts = key.Name.Split('/');
        if (parts.Length != 3 || context.JobDetail.Key.Group != JobGroup ||
            !Guid.TryParseExact(parts[0], "N", out var id) || !Key(id).Equals(context.JobDetail.Key) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) ||
            !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var generation))
        {
            return null;
        }

        return new ProcessingDispatch(id, attempt, generation, ProcessingJobStatus.Queued, null);
    }

    private static async Task ScheduleAsync(IScheduler scheduler, ProcessingDispatch dispatch, CancellationToken ct)
    {
        var jobKey = Key(dispatch.JobId);
        var triggerKey = new TriggerKey(
            FormattableString.Invariant($"{dispatch.JobId:N}/{dispatch.Attempt}/{dispatch.Generation}"), JobGroup);
        if (await scheduler.Exists(triggerKey, ct))
        {
            return;
        }

        if (!await scheduler.Exists(jobKey, ct))
        {
            var job = JobBuilder.Create<ReceiptProcessingQuartzJob>()
                .WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
            try
            {
                await scheduler.AddJob(job, cancellationToken: ct);
            }
            catch (ObjectAlreadyExistsException)
            {
                // Reconciliation and the caller can discover the same committed job.
            }
        }

        var trigger = TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(jobKey)
            .StartAt(dispatch.NotBefore!.Value)
            .WithSimpleSchedule(schedule => schedule.WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow))
            .Build();
        try
        {
            await scheduler.ScheduleJob(trigger, cancellationToken: ct);
        }
        catch (ObjectAlreadyExistsException)
        {
            // The deterministic trigger is already owned by Quartz.
        }
    }

    private static JobKey Key(Guid jobId) => new(jobId.ToString("N"), JobGroup);
}
