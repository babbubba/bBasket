using bBasket.Infrastructure.NutritionExtraction;
using Microsoft.Extensions.Logging;
using Quartz;

namespace bBasket.Infrastructure.Processing;

[DisallowConcurrentExecution]
internal sealed class ReceiptProcessingQuartzJob(
    ProcessingJobStore jobs,
    ProcessingJobDispatcher dispatcher,
    IReceiptProcessingStage stage,
    TimeProvider clock,
    ILogger<ReceiptProcessingQuartzJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (ProcessingJobDispatcher.FromQuartz(context) is not { } dispatch ||
            await jobs.BeginAsync(dispatch, context.Recovering, cancellationToken) is not { } execution)
        {
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining = execution.DeadlineAt - clock.GetUtcNow();
        deadline.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);

        ProcessingResult outcome;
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
            outcome = new ProcessingResult(ProcessingOutcome.Failed);
        }
        catch (Exception)
        {
            logger.LogWarning("Receipt processing stage failed unexpectedly.");
            outcome = new ProcessingResult(ProcessingOutcome.Failed);
        }

        if (await jobs.CompleteAsync(execution, outcome, cancellationToken))
        {
            await dispatcher.DispatchScopedAsync(execution.JobId, execution.WorkspaceId, cancellationToken);
        }
    }
}

internal sealed class ProcessingReconciliationQuartzJob(ProcessingJobDispatcher dispatcher, NutritionJobDispatcher nutrition) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        await dispatcher.ReconcileAsync(context.Scheduler, cancellationToken);
        await nutrition.ReconcileAsync(context.Scheduler, cancellationToken);
    }
}

internal sealed class StubReceiptProcessingStage : IReceiptProcessingStage
{
    public Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken)
        => Task.FromResult(new ProcessingResult(ProcessingOutcome.Succeeded));
}
