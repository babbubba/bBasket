using System.Collections.Concurrent;
using bBasket.Infrastructure;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quartz;

var connection = Environment.GetEnvironmentVariable("BBASKET_T10_TEST_CONNECTION")
    ?? throw new InvalidOperationException("Set the dedicated disposable PostgreSQL connection for this probe.");
var builder = Host.CreateApplicationBuilder([]);
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:Basket"] = connection,
    ["Processing:Enabled"] = "true"
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<ProbeSignals>();
builder.Services.AddScoped<IReceiptProcessingStage, ProbeStage>();

using var host = builder.Build();
var services = host.Services;
var signals = services.GetRequiredService<ProbeSignals>();
var store = services.GetRequiredService<ProcessingJobStore>();
var mode = args.FirstOrDefault() ?? "exercise";

if (mode == "seed-crash")
{
    Console.WriteLine((await SeedAsync("recovery")).JobId);
    return;
}

if (mode is "crash" or "recover")
{
    var id = Guid.Parse(args[1]);
    await host.StartAsync();
    var execution = await signals.EnteredAsync("recovery");
    Ensure(execution.JobId == id, "unexpected recovery job");
    if (mode == "crash")
    {
        Ensure(execution.Generation == 1 && (await ReadAsync(id)).Job.CallsUsed == 1, "crash fixture lacks committed call");
        Console.WriteLine("READY_FOR_PROCESS_KILL");
        await Task.Delay(Timeout.InfiniteTimeSpan);
        return;
    }

    Ensure(execution.Generation == 2 && execution.Attempt == 1 && execution.CallsUsed == 1, "recovery lost generation, attempt, or budget");
    var stale = execution with { Generation = 1 };
    Ensure(!await store.ReserveCallAsync(stale), "old execution reserved a provider call");
    await store.CompleteAsync(stale, new(ProcessingOutcome.Succeeded), default);
    Ensure((await ReadAsync(id)).Job.Status == ProcessingJobStatus.Running, "old result committed during recovery");
    signals.Release("recovery");
    var replayed = await WaitAsync(id, ProcessingJobStatus.Succeeded);
    Ensure(replayed.Job.CallsUsed == 2 && replayed.Draft.Version == 2, "recovery did not commit exactly once");
    await host.StopAsync();
    Console.WriteLine("PASS crash recovery, stale generation fence, durable calls and one draft commit");
    return;
}

Ensure(mode == "exercise", "unknown probe mode");
var gap = await SeedAsync("gap");
var orphan = await SeedAsync("orphan");
await InWorkspaceAsync(orphan.WorkspaceId, async (db, _) =>
{
    var job = await db.ProcessingJobs.SingleAsync(row => row.Id == orphan.JobId);
    job.Status = ProcessingJobStatus.Running;
    job.ExecutionGeneration = 1;
    job.NextAttemptAt = null;
    job.DeadlineAt = DateTimeOffset.UtcNow.AddMinutes(10);
    await db.SaveChangesAsync();
});
await host.StartAsync();
var repaired = await WaitAsync(gap.JobId, ProcessingJobStatus.Succeeded);
Ensure(repaired.Draft.Version == 2, "gap repair did not publish one draft result");
var fenced = await WaitAsync(orphan.JobId, ProcessingJobStatus.Failed);
Ensure(fenced.Job.LastError == ProcessingError.RecoveryMissing && fenced.Job.ExecutionGeneration == 2,
    "orphan had no explicit terminal fence");
Console.WriteLine("PASS startup commit/schedule gap and explicit orphan fencing");

var retry = await SeedAsync("retry");
await DispatchAsync(retry);
var budget = await SeedAsync("budget");
await DispatchAsync(budget);
var exhausted = await WaitAsync(budget.JobId, ProcessingJobStatus.Failed);
Ensure(exhausted.Job.CallsUsed == 8 && exhausted.Job.LastError == ProcessingError.BudgetExceeded, "provider budget exceeded");
Console.WriteLine("PASS durable provider budget");

var cancelled = await SeedAsync("cancel");
await DispatchAsync(cancelled);
var cancelledRun = await signals.EnteredAsync("cancel");
await InWorkspaceAsync(cancelled.WorkspaceId, async (_, queue) =>
    Ensure(await queue.CancelAsync(cancelled.JobId), "cancel was not committed"));
Ensure(!await store.ReserveCallAsync(cancelledRun), "cancelled execution reserved a call");
await store.CompleteAsync(cancelledRun, new(ProcessingOutcome.Succeeded), default);
signals.Release("cancel");
var cancelledState = await WaitAsync(cancelled.JobId, ProcessingJobStatus.Cancelled);
Ensure(cancelledState.Job.ExecutionGeneration == 2 && cancelledState.Draft.Version == 2, "late result changed cancellation");

var voided = await SeedAsync("void");
await DispatchAsync(voided);
await signals.EnteredAsync("void");
await InWorkspaceAsync(voided.WorkspaceId, async (db, _) =>
{
    var receipt = await db.Receipts.SingleAsync(row => row.Id == voided.ReceiptId);
    receipt.Status = ReceiptStatus.Voided;
    receipt.WorkingDraftId = null;
    receipt.Version++;
    await db.SaveChangesAsync();
});
signals.Release("void");
var staleTarget = await WaitAsync(voided.JobId, ProcessingJobStatus.Cancelled);
Ensure(staleTarget.Job.LastError == ProcessingError.TargetChanged && staleTarget.Draft.Version == 1,
    "late result changed a voided target");
Console.WriteLine("PASS late result rejected after cancel and void");

var replay = await SeedAsync("replay");
await Task.WhenAll(DispatchAsync(replay), DispatchAsync(replay));
var completed = await WaitAsync(replay.JobId, ProcessingJobStatus.Succeeded);
var completedRun = await signals.EnteredAsync("replay");
await store.CompleteAsync(completedRun, new(ProcessingOutcome.Succeeded), default);
await DispatchAsync(replay);
completed = await ReadAsync(replay.JobId);
Ensure(completed.Job.ExecutionGeneration == 1 && completed.Draft.Version == 2, "replay produced a second commit");
Console.WriteLine("PASS deterministic dispatch replay and one business commit");

var retried = await WaitAsync(retry.JobId, ProcessingJobStatus.Failed, TimeSpan.FromSeconds(100));
Ensure(retried.Job.Attempt == 3 && retried.Job.ExecutionGeneration == 3 && retried.Job.CallsUsed == 3 &&
    retried.Job.LastError == ProcessingError.Transient && retried.Draft.Version == 2, "transient retry cap violated");
await host.StopAsync();
Console.WriteLine("PASS persistent one-policy retry cap with actual retry delays");

async Task DispatchAsync(Fixture fixture)
    => await InWorkspaceAsync(fixture.WorkspaceId, (_, queue) => queue.DispatchAfterCommitAsync(fixture.JobId));

async Task InWorkspaceAsync(Guid workspaceId, Func<BasketDbContext, ReceiptProcessingQueue, Task> action)
{
    await using var scope = services.CreateAsyncScope();
    scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspaceId);
    await action(scope.ServiceProvider.GetRequiredService<BasketDbContext>(),
        scope.ServiceProvider.GetRequiredService<ReceiptProcessingQueue>());
}

async Task<Fixture> SeedAsync(string profile)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
    await using var transaction = await db.Database.BeginTransactionAsync();
    var now = DateTimeOffset.UtcNow;
    var workspace = new Workspace { Id = Guid.NewGuid(), Name = "Synthetic processing fixture" };
    var user = new BasketUser { Id = Guid.NewGuid(), UserName = $"fixture-{Guid.NewGuid():N}" };
    db.Workspaces.Add(workspace);
    db.Users.Add(user);
    await db.SaveChangesAsync();
    scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace.Id);
    db.WorkspaceAccesses.Add(new WorkspaceAccess { WorkspaceId = workspace.Id, UserId = user.Id });
    var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, CreatedAt = now };
    db.Receipts.Add(receipt);
    await db.SaveChangesAsync();
    var draft = new ReceiptDraft
    {
        Id = Guid.NewGuid(), WorkspaceId = workspace.Id, ReceiptId = receipt.Id, Status = ReceiptDraftStatus.Processing,
        CreatedAt = now, UpdatedAt = now
    };
    db.ReceiptDrafts.Add(draft);
    receipt.WorkingDraftId = draft.Id;
    var id = scope.ServiceProvider.GetRequiredService<ReceiptProcessingQueue>().Add(draft, user.Id, profile);
    await db.SaveChangesAsync();
    await transaction.CommitAsync();
    return new Fixture(id, workspace.Id, receipt.Id);
}

async Task<(ProcessingJob Job, ReceiptDraft Draft)> ReadAsync(Guid id)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
    var job = await db.ProcessingJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id);
    scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(job.WorkspaceId);
    var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == job.DraftId);
    return (job, draft);
}

async Task<(ProcessingJob Job, ReceiptDraft Draft)> WaitAsync(Guid id, ProcessingJobStatus status, TimeSpan? timeout = null)
{
    using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
    while (!deadline.IsCancellationRequested)
    {
        var current = await ReadAsync(id);
        if (current.Job.Status == status)
        {
            return current;
        }
        await Task.Delay(200, deadline.Token);
    }
    throw new TimeoutException($"Expected processing status {status}.");
}

static void Ensure(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

internal sealed record Fixture(Guid JobId, Guid WorkspaceId, Guid ReceiptId);

internal sealed class ProbeSignals
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ProcessingExecution>> executions = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> releases = new();

    public Task<ProcessingExecution> EnteredAsync(string name)
        => executions.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously))
            .Task.WaitAsync(TimeSpan.FromSeconds(30));

    public void Enter(ProcessingExecution execution)
        => executions.GetOrAdd(execution.ConfigurationVersion, _ => new(TaskCreationOptions.RunContinuationsAsynchronously))
            .TrySetResult(execution);

    public Task AwaitReleaseAsync(string name)
        => releases.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public void Release(string name)
        => releases.GetOrAdd(name, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
}

internal sealed class ProbeStage(ProcessingJobStore store, ProbeSignals signals) : IReceiptProcessingStage
{
    public async Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken)
    {
        var name = execution.ConfigurationVersion;
        var callCount = name == "budget" ? 9 : 1;
        for (var call = 0; call < callCount; call++)
        {
            if (!await store.ReserveCallAsync(execution, cancellationToken))
            {
                break;
            }
        }

        signals.Enter(execution);
        if (name is "cancel" or "void" or "recovery")
        {
            // The cancel/void proof deliberately simulates a late external callback.
            await signals.AwaitReleaseAsync(name);
        }
        return new ProcessingResult(name == "retry" ? ProcessingOutcome.TransientFailure : ProcessingOutcome.Succeeded);
    }
}
