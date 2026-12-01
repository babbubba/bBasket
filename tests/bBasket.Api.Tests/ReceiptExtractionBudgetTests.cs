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
    [InlineData(1, 10)]
    [InlineData(4, 16)]
    [InlineData(6, 20)]
    [InlineData(9, 26)]
    [InlineData(11, 30)]
    [InlineData(12, 30)]
    [InlineData(1000, 30)]
    public void Budget_is_proportional_to_segments_and_capped(int segments, int expected)
        => Assert.Equal(expected, ReceiptExtractionBudget.Default.BudgetFor(segments));

    [Theory]
    [InlineData(6, 20, 6)]
    [InlineData(9, 26, 9)]
    [InlineData(20, 30, 11)]
    [InlineData(20, 26, 10)]
    [InlineData(4, 16, 4)]
    [InlineData(4, 10, 2)]
    [InlineData(6, 10, 2)]
    public void Only_segments_the_persisted_budget_pays_for_may_start(int segments, int persisted, int expected)
        => Assert.Equal(expected, ReceiptExtractionBudget.Default.AffordableSegments(segments, persisted));

    [Fact]
    public void A_segment_read_in_several_tiles_costs_one_call_per_extra_tile()
    {
        var budget = ReceiptExtractionBudget.Default;
        Assert.Equal([2, 2, 3, 4], new[] { 0, 1, 2, 3 }.Select(budget.CallsFor));
        Assert.Equal(3, new ReceiptExtractionBudget(CallsPerSegment: 3).CallsFor(1));
        Assert.Equal(5, new ReceiptExtractionBudget(CallsPerSegment: 3).CallsFor(3));
        // 1 + 2 + 1 tiles: 2 + 3 + 2 calls, plus both reserves.
        Assert.Equal(15, budget.BudgetFor([1, 2, 1]));
        // The same count of single-tile segments agrees with the plain overload.
        Assert.Equal(budget.BudgetFor(4), budget.BudgetFor([1, 1, 1, 1]));
        Assert.Equal(11, budget.BudgetFor([2]));
        Assert.Equal(30, budget.BudgetFor(Enumerable.Repeat(3, 10).ToArray()));
    }

    [Theory]
    [InlineData(new[] { 2, 2, 2 }, 17, 3)]
    // Nine two-tile segments: 27 calls plus the reserves exceed the cap of 30, which leaves room for seven (21 of 22 calls).
    [InlineData(new[] { 2, 2, 2, 2, 2, 2, 2, 2, 2 }, 30, 7)]
    // The persisted budget has the last word: 11 minus the resolution reserve pays for one two-tile segment (3 calls) and a single-tile one.
    [InlineData(new[] { 2, 1, 2 }, 11, 2)]
    // A segment that does not fit stops the run: the single-tile segment after it is not started either.
    [InlineData(new[] { 1, 3, 1 }, 11, 1)]
    [InlineData(new[] { 4 }, 10, 0)]
    [InlineData(new[] { 1, 2 }, 13, 2)]
    public void Only_segments_the_persisted_budget_pays_for_start_whatever_their_tile_count(int[] tiles, int persisted, int expected)
        => Assert.Equal(expected, ReceiptExtractionBudget.Default.AffordableSegments(tiles, persisted));

    [Fact]
    public void Tile_plan_balances_tall_segments_and_leaves_ordinary_ones_whole()
    {
        var options = new ReceiptTranscriptionOptions();
        Assert.Equal([new TranscriptionBand(0, 1008), new TranscriptionBand(912, 1008)], options.Plan(1080, 1920));
        // Not taller than 1.4 times the width: one band covering the segment, exactly as before tiling existed.
        Assert.Equal([new TranscriptionBand(0, 2048)], options.Plan(1536, 2048));
        Assert.Equal([new TranscriptionBand(0, 1512)], options.Plan(1080, 1512));
        Assert.Equal(2, options.Plan(1080, 1513).Count);
        // A segment of twice its width (the tallest the planner produces) needs two tiles; narrow slivers need more, up to the bound.
        Assert.Equal(2, options.Plan(1000, 2000).Count);
        Assert.Equal(ReceiptTranscriptionOptions.MaxTiles, options.Plan(100, 1024).Count);
        // Every tile is at most as tall as the aspect allows (unless the bound on tiles applies), the first starts at the top, the last ends at the bottom.
        foreach (var (width, height) in new[] { (1080, 1920), (900, 1800), (600, 1200), (1200, 2400), (300, 1024) })
        {
            var bands = options.Plan(width, height);
            Assert.Equal(0, bands[0].Top);
            Assert.Equal(height, bands[^1].Top + bands[^1].Height);
            Assert.All(bands, band => Assert.True(band.Height <= width * options.MaxAspect));
            for (var index = 1; index < bands.Count; index++)
                Assert.True(bands[index - 1].Top + bands[index - 1].Height - bands[index].Top >= options.OverlapPixels);
        }
        // Configurable: a larger aspect keeps a 1080x1920 segment whole, an overlap of zero abuts the tiles.
        Assert.Single(new ReceiptTranscriptionOptions(1.8m).Plan(1080, 1920));
        Assert.Equal([new TranscriptionBand(0, 960), new TranscriptionBand(960, 960)], new ReceiptTranscriptionOptions(1.4m, 0).Plan(1080, 1920));
        Assert.Equal(3, new ReceiptExtractionBudget().TilesFor(300, 1000));
    }

    [Fact]
    public void Transcription_configuration_defaults_and_overrides_are_validated()
    {
        static IConfiguration Config(params (string Key, string Value)[] values) => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(item => $"{ReceiptTranscriptionOptions.SectionName}:{item.Key}", item => (string?)item.Value))
            .Build();

        Assert.Equal(new ReceiptTranscriptionOptions(), ReceiptTranscriptionOptions.From(Config()));
        Assert.Equal(new ReceiptTranscriptionOptions(1.6m, 64), ReceiptTranscriptionOptions.From(Config(("MaxAspect", "1.6"), ("OverlapPixels", "64"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptTranscriptionOptions.From(Config(("MaxAspect", "0.9"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptTranscriptionOptions.From(Config(("MaxAspect", "11"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptTranscriptionOptions.From(Config(("MaxAspect", "tall"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptTranscriptionOptions.From(Config(("OverlapPixels", "513"))));
        Assert.Throws<InvalidOperationException>(() => ReceiptTranscriptionOptions.From(Config(("OverlapPixels", "-1"))));
        // The budget carries the transcription options read from the same configuration.
        var budget = ReceiptExtractionBudget.From(Config(("MaxAspect", "2")));
        Assert.Equal(2m, budget.Transcription.MaxAspect);
        Assert.Equal(1, budget.TilesFor(1000, 2000));
    }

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
        Assert.Equal(new ReceiptExtractionBudget(2, 2, 30, 4), ReceiptExtractionBudget.From(Config(("ResolutionCalls", "4"))));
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
