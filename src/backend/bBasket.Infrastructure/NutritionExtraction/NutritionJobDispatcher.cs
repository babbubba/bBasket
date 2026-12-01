using System.Globalization;
using Microsoft.Extensions.Logging;
using Quartz;
using bBasket.Infrastructure.Processing;

namespace bBasket.Infrastructure.NutritionExtraction;

/// <summary>Schedules nutrition jobs on the shared Quartz scheduler (own job group, deterministic per-generation triggers).</summary>
public sealed class NutritionJobDispatcher(ISchedulerFactory schedulers, NutritionJobStore jobs, ILogger<NutritionJobDispatcher> logger)
{
    internal const string JobGroup = "nutrition";

    /// <summary>Schedules a job already committed with its capture; a failure here is picked up by reconciliation.</summary>
    public Task DispatchAfterCommitAsync(Guid jobId, Guid workspaceId, CancellationToken ct)
        => DispatchScopedAsync(jobId, workspaceId, ct);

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
                logger.LogWarning("Nutrition dispatch deferred to reconciliation.");
            }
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

                // The single Quartz thread excludes a concurrent local handler: a Running job with neither a stored trigger
                // nor a firing instance lost its worker and is fenced instead of calling the provider again.
                var key = Key(dispatch.JobId);
                var triggers = await scheduler.QueryTriggers(new TriggerQuery { Job = key, Take = 1 }, ct);
                var firings = await scheduler.QueryFireInstances(new FireInstanceQuery { Job = key, State = null, Take = 1 }, ct);
                if (triggers.Items.Count == 0 && firings.Items.Count == 0) await jobs.FailOrphanAsync(dispatch, ct);
            }

            if (candidates.Count < 64) return;
            last = candidates[^1].JobId;
        }
    }

    internal static NutritionDispatch? FromQuartz(IJobExecutionContext context)
    {
        var key = context.Recovering ? context.RecoveringTriggerKey : context.Trigger.Key;
        if (key?.Group != JobGroup) return null;

        var parts = key.Name.Split('/');
        if (parts.Length != 3 || context.JobDetail.Key.Group != JobGroup ||
            !Guid.TryParseExact(parts[0], "N", out var id) || !Key(id).Equals(context.JobDetail.Key) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) ||
            !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var generation))
            return null;

        return new NutritionDispatch(id, attempt, generation, ProcessingJobStatus.Queued, null);
    }

    private static async Task ScheduleAsync(IScheduler scheduler, NutritionDispatch dispatch, CancellationToken ct)
    {
        var jobKey = Key(dispatch.JobId);
        var triggerKey = new TriggerKey(
            FormattableString.Invariant($"{dispatch.JobId:N}/{dispatch.Attempt}/{dispatch.Generation}"), JobGroup);
        if (await scheduler.Exists(triggerKey, ct)) return;

        if (!await scheduler.Exists(jobKey, ct))
        {
            var job = JobBuilder.Create<NutritionExtractionQuartzJob>().WithIdentity(jobKey).StoreDurably().RequestRecovery().Build();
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

[DisallowConcurrentExecution]
internal sealed class NutritionExtractionQuartzJob(
    NutritionJobStore jobs,
    NutritionJobDispatcher dispatcher,
    NutritionExtractionStage stage,
    TimeProvider clock,
    ILogger<NutritionExtractionQuartzJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (NutritionJobDispatcher.FromQuartz(context) is not { } dispatch ||
            await jobs.BeginAsync(dispatch, context.Recovering, cancellationToken) is not { } execution)
            return;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining = execution.DeadlineAt - clock.GetUtcNow();
        deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);

        NutritionResult outcome;
        try
        {
            outcome = await stage.ExecuteAsync(execution, deadline.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            outcome = new NutritionResult(NutritionOutcome.Failed, NutritionJobError.DeadlineExpired);
        }
        catch (Exception)
        {
            logger.LogWarning("Nutrition extraction stage failed unexpectedly.");
            outcome = new NutritionResult(NutritionOutcome.Failed, NutritionJobError.StageFailed);
        }

        if (await jobs.CompleteAsync(execution, outcome, cancellationToken))
            await dispatcher.DispatchScopedAsync(execution.JobId, execution.WorkspaceId, cancellationToken);
    }
}
