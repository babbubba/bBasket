using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class ReceiptExtractionBudgetUnitTests
{
    [Theory]
    [InlineData(1, 8)]
    [InlineData(4, 14)]
    [InlineData(6, 18)]
    [InlineData(9, 24)]
    [InlineData(11, 28)]
    [InlineData(12, 28)]
    [InlineData(1000, 28)]
    public void Budget_is_proportional_to_segments_and_capped(int segments, int expected)
        => Assert.Equal(expected, ReceiptExtractionBudget.Default.BudgetFor(segments));

    [Theory]
    [InlineData(6, 18, 6)]
    [InlineData(9, 24, 9)]
    [InlineData(20, 28, 11)]
    [InlineData(20, 24, 10)]
    [InlineData(4, 14, 4)]
    [InlineData(4, 8, 2)]
    [InlineData(6, 8, 2)]
    public void Only_segments_the_persisted_budget_pays_for_may_start(int segments, int persisted, int expected)
        => Assert.Equal(expected, ReceiptExtractionBudget.Default.AffordableSegments(segments, persisted));

    [Fact]
    public void Configuration_defaults_and_overrides_are_validated()
    {
        static IConfiguration Config(params (string Key, string Value)[] values) => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(item => $"{ReceiptExtractionBudget.SectionName}:{item.Key}", item => (string?)item.Value))
            .Build();

        Assert.Equal(new ReceiptExtractionBudget(), ReceiptExtractionBudget.From(Config()));
        Assert.Equal(new ReceiptExtractionBudget(3, 1, 30),
            ReceiptExtractionBudget.From(Config(("CallsPerSegment", "3"), ("RepairReserve", "1"), ("MaxCallsPerJob", "30"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("CallsPerSegment", "1"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("MaxCallsPerJob", "65"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("MaxCallsPerJob", "3"))));
        // The cap must leave room for one segment, the repair reserve and the resolution reserve.
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("MaxCallsPerJob", "7"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("ResolutionCalls", "17"))));
        Assert.Equal(new ReceiptExtractionBudget(2, 2, 28, 6), ReceiptExtractionBudget.From(Config(("ResolutionCalls", "6"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("RepairReserve", "-1"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptExtractionBudget.From(Config(("RepairReserve", "many"))));
    }
}

[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptExtractionBudgetStoreTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Budget_is_fixed_before_the_first_call_and_never_raised_afterwards()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var workspace = scope.ServiceProvider.GetRequiredService<WorkspaceScope>();
        var profiles = scope.ServiceProvider.GetRequiredService<AiConfigurationStore>();
        var jobs = scope.ServiceProvider.GetRequiredService<ProcessingJobStore>();
        var actor = factory.AccountA;
        workspace.Bind(actor.WorkspaceId!.Value);
        using var scheduling = new ServiceCollection().AddLogging().AddQuartz().BuildServiceProvider();
        var dispatcher = new ProcessingJobDispatcher(scheduling.GetRequiredService<ISchedulerFactory>(), jobs,
            NullLogger<ProcessingJobDispatcher>.Instance);
        var queue = new ReceiptProcessingQueue(db, workspace, dispatcher, jobs, TimeProvider.System, profiles);
        var execution = await CreateRunningJobAsync(db, queue, actor);

        // Computed from the segmentation before any call, clamped to the table's absolute bound.
        Assert.Equal(64, await jobs.FixCallBudgetAsync(execution, 1000, default));
        Assert.Equal(14, await jobs.FixCallBudgetAsync(execution, 14, default));
        Assert.Equal(14, await Budget(db, execution));

        // Once a call is spent the budget is frozen, whatever the next computation says.
        Assert.True(await jobs.ReserveCallAsync(execution));
        Assert.Equal(14, await jobs.FixCallBudgetAsync(execution, 24, default));
        Assert.Equal(14, await Budget(db, execution));

        // A retry (attempt 2) never raises it either, even when no call is recorded.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE processing.jobs SET attempt = 2, calls_used = 0 WHERE id = {execution.JobId} AND workspace_id = {execution.WorkspaceId}");
        Assert.Equal(14, await jobs.FixCallBudgetAsync(execution with { Attempt = 2, CallsUsed = 0 }, 24, default));
        Assert.Equal(14, await Budget(db, execution));
    }

    private static Task<int> Budget(BasketDbContext db, ProcessingExecution execution)
        => db.ProcessingJobs.AsNoTracking().Where(row => row.Id == execution.JobId).Select(row => row.CallBudget).SingleAsync();

    private static async Task<ProcessingExecution> CreateRunningJobAsync(BasketDbContext db, ReceiptProcessingQueue queue,
        IdentityDatabase.TestAccount actor)
    {
        var now = DateTimeOffset.UtcNow;
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = actor.WorkspaceId!.Value, CreatedAt = now };
        var draft = new ReceiptDraft
        {
            Id = Guid.NewGuid(), ReceiptId = receipt.Id, WorkspaceId = receipt.WorkspaceId, Status = ReceiptDraftStatus.Processing,
            CreatedAt = now, UpdatedAt = now
        };
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        db.ReceiptDrafts.Add(draft);
        await db.SaveChangesAsync();
        receipt.WorkingDraftId = draft.Id;
        var jobId = await queue.AddAsync(draft, actor.Id);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        var deadline = now.AddMinutes(10);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE processing.jobs SET status = 'Running', checkpoint = 'Started', execution_generation = 1,
                next_attempt_at = NULL, deadline_at = {deadline}
            WHERE id = {jobId} AND workspace_id = {actor.WorkspaceId}
            """);
        var pinned = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == jobId)
            .Select(row => row.ConfigurationVersion).SingleAsync();
        return new ProcessingExecution(jobId, receipt.WorkspaceId, draft.Id, 1, 1, 0, deadline, pinned, ProcessingCheckpoint.Started);
    }
}
