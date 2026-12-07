using System.Globalization;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Quartz;

namespace bBasket.Infrastructure.Ai;

// Values are persisted by name: never rename or reorder existing members.
public enum AiOperationKind { ReceiptJob, NutritionJob, Probe, Direct, Verification }
public enum AiProviderOutcome { Pending, Succeeded, Failed, NotDispatched, Unknown }

/// <summary>
/// One row per AI call attempt (OR03). Technical ledger only: never prompt, image or response content, never a price computed
/// from a list. Unknown/Pending cost is null, never zero. Rows of the Fake provider are kept but excluded from real KPIs.
/// </summary>
public sealed class AiUsageCall
{
    public Guid Id { get; set; }
    public AiOperationKind OperationKind { get; set; }
    public Guid OperationId { get; set; }
    /// <summary>Only from the trusted processing context, never from a request body.</summary>
    public Guid? WorkspaceId { get; set; }
    public int? Attempt { get; set; }
    public long? ExecutionGeneration { get; set; }
    public int? CallOrdinal { get; set; }
    public string? ConfigurationRevision { get; set; }
    public string ContractVersion { get; set; } = "";
    public AiSpecialist Specialist { get; set; }
    public AiProviderKind Provider { get; set; }
    public string RequestedModel { get; set; } = "";
    public string? ActualModel { get; set; }
    public string? UpstreamProvider { get; set; }
    public string? ExternalGenerationId { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? TotalTokens { get; set; }
    public long? ReasoningTokens { get; set; }
    public long? CachedTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public decimal? CostUsd { get; set; }
    /// <summary>
    /// Cost read back from the provider (GET /generation). It never replaces the CostUsd of a Reported row: a difference between
    /// the two is the recorded discrepancy. For an Unknown row it is the value that made the row Reconciled.
    /// </summary>
    public decimal? ReconciledCostUsd { get; set; }
    /// <summary>Last reconciliation attempt (found or not): rotates the batch so a stubborn row cannot starve the others.</summary>
    public DateTimeOffset? ReconcileCheckedAt { get; set; }
    public AiCostStatus CostStatus { get; set; }
    public AiProviderOutcome ProviderOutcome { get; set; }
    /// <summary>"Validated", an AiFailureCode name, or null when no validation ran.</summary>
    public string? ValidationOutcome { get; set; }
    public string? FinishReason { get; set; }
    public string? ErrorCode { get; set; }
    /// <summary>
    /// Data-retention policy the request body actually carried (ADR-35): "protected" (ZDR, data_collection deny) or "permissive".
    /// Null for local providers and for calls that never reached the provider adapter's request (refused before dispatch, or
    /// aborted before an answer or a transport error was observed) and for rows written before ADR-35.
    /// </summary>
    public string? DataPolicy { get; set; }
    /// <summary>Generation budget the request asked for (max_tokens: reasoning + visible output); null for rows written before the budget was recorded.</summary>
    public int? MaxOutputTokensRequested { get; set; }
    /// <summary>
    /// Reasoning setting the request asked for, a stable text code: off, effort:{level}, budget:{tokens}, model-default, legacy-unset (revision
    /// saved before the setting existed), sparky-deploy (the deployment's DisableThinking flag decides). Null for Fake and for older rows.
    /// </summary>
    public string? ReasoningRequested { get; set; }
    /// <summary>Tokens of the visible answer (output minus reasoning); null when unknown.</summary>
    public long? VisibleOutputTokens { get; set; }
    /// <summary>True = the provider reported the visible tokens; false = derived as output minus reasoning (OpenRouter reports only the two totals); null with no value.</summary>
    public bool? VisibleOutputMeasured { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? MeteredAt { get; set; }
    public int? LatencyMs { get; set; }
}

/// <summary>Single-row optional local monthly budget for cloud (OpenRouter) calls. Version is the optimistic-concurrency token.</summary>
public sealed class AiUsageBudgetRow
{
    public short Id { get; set; } = 1;
    public decimal LimitUsd { get; set; }
    public int WarnPercent { get; set; } = 80;
    public bool Enabled { get; set; }
    public long Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal static class AiUsageModel
{
    public static void Configure(ModelBuilder model)
    {
        model.HasDbFunction(typeof(AiUsageQueries).GetMethod(nameof(AiUsageQueries.LocalTimestamp))!).HasName("timezone").IsBuiltIn();
        model.Entity<AiUsageCall>(call =>
        {
            call.ToTable("ai_usage_calls", "processing", table =>
            {
                table.HasCheckConstraint("ck_ai_usage_calls_cost", "cost_usd IS NULL OR cost_usd >= 0");
                table.HasCheckConstraint("ck_ai_usage_calls_data_policy", "data_policy IS NULL OR data_policy IN ('protected', 'permissive')");
                table.HasCheckConstraint("ck_ai_usage_calls_generation_budget", "max_output_tokens_requested IS NULL OR max_output_tokens_requested > 0");
                table.HasCheckConstraint("ck_ai_usage_calls_visible_tokens",
                    "(visible_output_tokens IS NULL) = (visible_output_measured IS NULL) AND (visible_output_tokens IS NULL OR visible_output_tokens >= 0)");
            });
            call.HasKey(row => row.Id);
            call.Property(row => row.Id).ValueGeneratedNever();
            call.Property(row => row.OperationKind).HasConversion<string>().HasMaxLength(16);
            call.Property(row => row.ConfigurationRevision).HasMaxLength(64);
            call.Property(row => row.ContractVersion).HasMaxLength(64);
            call.Property(row => row.Specialist).HasConversion<string>().HasMaxLength(32);
            call.Property(row => row.Provider).HasConversion<string>().HasMaxLength(16);
            call.Property(row => row.RequestedModel).HasMaxLength(128);
            call.Property(row => row.ActualModel).HasMaxLength(128);
            call.Property(row => row.UpstreamProvider).HasMaxLength(128);
            call.Property(row => row.ExternalGenerationId).HasMaxLength(128);
            call.Property(row => row.CostUsd).HasColumnType("numeric(28,12)");
            call.Property(row => row.ReconciledCostUsd).HasColumnType("numeric(28,12)");
            call.Property(row => row.CostStatus).HasConversion<string>().HasMaxLength(16);
            call.Property(row => row.ProviderOutcome).HasConversion<string>().HasMaxLength(16);
            call.Property(row => row.ValidationOutcome).HasMaxLength(32);
            call.Property(row => row.FinishReason).HasMaxLength(64);
            call.Property(row => row.ErrorCode).HasMaxLength(32);
            call.Property(row => row.DataPolicy).HasMaxLength(16);
            call.Property(row => row.ReasoningRequested).HasMaxLength(32);
            call.HasIndex(row => new { row.Provider, row.ExternalGenerationId }).IsUnique()
                .HasFilter("external_generation_id IS NOT NULL").HasDatabaseName("ux_ai_usage_calls_generation");
            call.HasIndex(row => row.StartedAt).HasDatabaseName("ix_ai_usage_calls_started");
            call.HasIndex(row => new { row.Provider, row.ActualModel, row.StartedAt }).HasDatabaseName("ix_ai_usage_calls_model");
            call.HasIndex(row => new { row.Specialist, row.StartedAt }).HasDatabaseName("ix_ai_usage_calls_specialist");
            call.HasIndex(row => new { row.OperationKind, row.OperationId }).HasDatabaseName("ix_ai_usage_calls_operation");
        });
        model.Entity<AiUsageBudgetRow>(budget =>
        {
            budget.ToTable("ai_usage_budget", "processing", table =>
                table.HasCheckConstraint("ck_ai_usage_budget", "id = 1 AND limit_usd >= 0 AND warn_percent BETWEEN 1 AND 100"));
            budget.HasKey(row => row.Id);
            budget.Property(row => row.Id).ValueGeneratedNever();
            budget.Property(row => row.LimitUsd).HasColumnType("numeric(28,12)");
        });
    }
}

/// <summary>Identity of one metered call as known to the harness. WorkspaceId comes from the trusted execution only.</summary>
internal sealed record AiUsageOperation(AiOperationKind Kind, Guid OperationId, Guid? WorkspaceId = null, int? Attempt = null,
    long? ExecutionGeneration = null, int? CallOrdinal = null, string? ConfigurationRevision = null);

public sealed record AiBudgetStatus(bool Enabled, decimal LimitUsd, int WarnPercent, long Version, decimal MonthSpentUsd,
    string State);

/// <summary>A ledger row with its local calendar day (Npgsql AT TIME ZONE), for server-side day bucketing in the reporting API.</summary>
public sealed class AiUsageCallDay
{
    public AiUsageCall Row { get; init; } = null!;
    public DateTime Day { get; init; }
}

public static class AiUsageQueries
{
    /// <summary>PostgreSQL timezone(zone, timestamptz): the local wall-clock timestamp. Mapped in <see cref="AiUsageModel"/>; server-side only.</summary>
    public static DateTime LocalTimestamp(string zone, DateTimeOffset at) => throw new NotSupportedException("Server-side only.");

    public static IQueryable<AiUsageCallDay> WithLocalDay(IQueryable<AiUsageCall> rows, string zone)
        => rows.Select(row => new AiUsageCallDay { Row = row, Day = LocalTimestamp(zone, row.StartedAt).Date });
}

public static class AiUsageBudgetStore
{
    public static DateTimeOffset MonthStart(DateTimeOffset now)
        => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Reported/reconciled OpenRouter cost of the current UTC calendar month. Unknown and pending count as zero.</summary>
    public static async Task<decimal> MonthSpendAsync(BasketDbContext db, DateTimeOffset now, CancellationToken token)
    {
        var start = MonthStart(now);
        return await db.Set<AiUsageCall>().AsNoTracking()
            .Where(row => row.Provider == AiProviderKind.OpenRouter && row.StartedAt >= start && row.StartedAt <= now &&
                          (row.CostStatus == AiCostStatus.Reported || row.CostStatus == AiCostStatus.Reconciled))
            .SumAsync(row => row.CostUsd ?? 0m, token);
    }

    public static async Task<AiBudgetStatus> GetAsync(BasketDbContext db, DateTimeOffset now, CancellationToken token)
    {
        var row = await db.Set<AiUsageBudgetRow>().AsNoTracking().SingleOrDefaultAsync(token);
        var spent = await MonthSpendAsync(db, now, token);
        if (row is null) return new AiBudgetStatus(false, 0m, 80, 0, spent, "disabled");
        var state = !row.Enabled ? "disabled"
            : spent >= row.LimitUsd ? "exceeded"
            : spent * 100m >= row.LimitUsd * row.WarnPercent ? "warning" : "ok";
        return new AiBudgetStatus(row.Enabled, row.LimitUsd, row.WarnPercent, row.Version, spent, state);
    }

    /// <summary>Returns false when expectedVersion is stale (HTTP 412 for the caller).</summary>
    public static async Task<bool> SaveAsync(BasketDbContext db, decimal limitUsd, int warnPercent, bool enabled,
        long expectedVersion, DateTimeOffset now, CancellationToken token)
    {
        if (expectedVersion == 0)
        {
            try
            {
                db.Add(new AiUsageBudgetRow { LimitUsd = limitUsd, WarnPercent = warnPercent, Enabled = enabled, Version = 1, UpdatedAt = now });
                await db.SaveChangesAsync(token);
                return true;
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                return false;
            }
        }
        var changed = await db.Set<AiUsageBudgetRow>().Where(row => row.Id == 1 && row.Version == expectedVersion)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.LimitUsd, limitUsd)
                .SetProperty(row => row.WarnPercent, warnPercent).SetProperty(row => row.Enabled, enabled)
                .SetProperty(row => row.Version, expectedVersion + 1).SetProperty(row => row.UpdatedAt, now), token);
        return changed == 1;
    }
}

internal readonly record struct AiUsageHandle(Guid Id, AiProviderKind Provider, DateTimeOffset StartedAt);

/// <summary>
/// Durable metering around one provider call. Every method uses its own short database timeout, independent of the
/// job's (possibly cancelled) token, and never throws: a metering failure must not repeat or hide an AI call.
/// </summary>
public sealed class AiUsageRecorder(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AiUsageRecorder> logger)
{
    internal static readonly TimeSpan DbTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan StalePending = TimeSpan.FromMinutes(15);

    /// <summary>True only for OpenRouter when the local budget is enabled and the month's reported spend reached the limit.</summary>
    internal async Task<bool> IsBudgetExhaustedAsync(AiProviderKind provider)
    {
        if (provider != AiProviderKind.OpenRouter) return false;
        try
        {
            using var timeout = new CancellationTokenSource(DbTimeout);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var budget = await db.Set<AiUsageBudgetRow>().AsNoTracking().SingleOrDefaultAsync(timeout.Token);
            if (budget is not { Enabled: true }) return false;
            // Unknown and pending calls count as zero: the budget is an estimate, the upstream key limit is the hard cap.
            return await AiUsageBudgetStore.MonthSpendAsync(db, clock.GetUtcNow(), timeout.Token) >= budget.LimitUsd;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("AI usage budget check failed ({Type}); continuing without local budget enforcement.", exception.GetType().Name);
            return false;
        }
    }

    /// <summary>Durable Pending row written BEFORE the provider is called. Null means the caller must not dispatch.</summary>
    internal async Task<AiUsageHandle?> BeginAsync(AiUsageOperation operation, AiSpecialist specialist, AiModelPin pin, string contractVersion,
        int? maxOutputTokens = null)
    {
        var row = NewRow(operation, specialist, pin, contractVersion, maxOutputTokens);
        row.CostStatus = AiCostStatus.Pending;
        row.ProviderOutcome = AiProviderOutcome.Pending;
        return await InsertAsync(row) ? new AiUsageHandle(row.Id, pin.Provider, row.StartedAt) : null;
    }

    /// <summary>Audit row for a call that was refused before dispatch (budget). Best effort.</summary>
    internal async Task RecordNotDispatchedAsync(AiUsageOperation operation, AiSpecialist specialist, AiModelPin pin,
        string contractVersion, AiFailureCode reason, int? maxOutputTokens = null)
    {
        var row = NewRow(operation, specialist, pin, contractVersion, maxOutputTokens);
        row.CostStatus = AiCostStatus.NotApplicable;
        row.ProviderOutcome = AiProviderOutcome.NotDispatched;
        row.ErrorCode = reason.ToString();
        row.CompletedAt = row.MeteredAt = row.StartedAt;
        await InsertAsync(row);
    }

    private AiUsageCall NewRow(AiUsageOperation operation, AiSpecialist specialist, AiModelPin pin, string contractVersion,
        int? maxOutputTokens) => new()
    {
        MaxOutputTokensRequested = maxOutputTokens ?? pin.MaxOutputTokens,
        ReasoningRequested = AiReasoningPolicy.Code(pin.Provider, pin.Reasoning),
        Id = Guid.NewGuid(),
        OperationKind = operation.Kind,
        OperationId = operation.OperationId,
        WorkspaceId = operation.WorkspaceId,
        Attempt = operation.Attempt,
        ExecutionGeneration = operation.ExecutionGeneration,
        CallOrdinal = operation.CallOrdinal,
        ConfigurationRevision = Clip(operation.ConfigurationRevision, 64),
        ContractVersion = Clip(contractVersion, 64)!,
        Specialist = specialist,
        Provider = pin.Provider,
        RequestedModel = Clip(pin.ServerModelId, 128)!,
        StartedAt = clock.GetUtcNow()
    };

    private async Task<bool> InsertAsync(AiUsageCall row)
    {
        try
        {
            using var timeout = new CancellationTokenSource(DbTimeout);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.Add(row);
            await db.SaveChangesAsync(timeout.Token);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogError("AI usage row could not be written ({Type}); the call is not dispatched.", exception.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Final metering after the provider answered. <paramref name="failure"/> is the mapped (validated) outcome.
    /// <paramref name="sentDataPolicy"/> is the policy the request carried when it left (<see cref="AiDispatchTrace"/>).
    /// </summary>
    internal Task CompleteAsync(AiUsageHandle handle, AiProviderResult response, AiFailure? failure, long latencyMs,
        string? sentDataPolicy = null)
    {
        var providerFailed = response.Failure is not null;
        // A cloud call that failed without any request leaving (no data policy recorded at send time, no usage or tokens: preflight
        // refusal, provider not configured) was never dispatched: no cost can exist, so it is not an Unknown-cost call.
        if (handle.Provider == AiProviderKind.OpenRouter && providerFailed && sentDataPolicy is null && response.Usage is null &&
            response.InputTokens is null && response.OutputTokens is null)
        {
            return FinishAsync(handle, response, AiProviderOutcome.NotDispatched, null, failure?.Code.ToString(), null,
                dispatched: false, sentDataPolicy);
        }
        return FinishAsync(handle, response, providerFailed ? AiProviderOutcome.Failed : AiProviderOutcome.Succeeded,
            providerFailed ? null : failure is null ? "Validated" : failure.Code.ToString(),
            failure?.Code.ToString(), latencyMs, dispatched: true, sentDataPolicy);
    }

    /// <summary>
    /// Exception, timeout or cancellation. After dispatch the provider may have billed: cost stays unknown, never zero. The policy
    /// recorded at send time is kept even without a result: the request (receipt photos included) did leave with it (ADR-35).
    /// </summary>
    internal Task AbortAsync(AiUsageHandle handle, bool dispatched, AiProviderResult? response, AiFailureCode code, long latencyMs,
        string? sentDataPolicy = null)
    {
        if (response is not null)
            return FinishAsync(handle, response, response.Failure is null ? AiProviderOutcome.Succeeded : AiProviderOutcome.Failed,
                null, code.ToString(), latencyMs, dispatched: true, sentDataPolicy);
        return FinishAsync(handle, null, dispatched ? AiProviderOutcome.Unknown : AiProviderOutcome.NotDispatched,
            null, code.ToString(), dispatched ? latencyMs : null, dispatched, sentDataPolicy);
    }

    private async Task FinishAsync(AiUsageHandle handle, AiProviderResult? response, AiProviderOutcome outcome,
        string? validation, string? errorCode, long? latencyMs, bool dispatched, string? sentDataPolicy)
    {
        var usage = response?.Usage;
        var cost = handle.Provider == AiProviderKind.OpenRouter && usage?.CostUsd is >= 0 ? usage.CostUsd : null;
        var status = handle.Provider != AiProviderKind.OpenRouter || !dispatched ? AiCostStatus.NotApplicable
            : cost is not null ? AiCostStatus.Reported : AiCostStatus.Unknown;
        var now = clock.GetUtcNow();
        var generation = Clip(usage?.ExternalGenerationId, 128);
        var actualModel = Clip(usage?.ActualModel, 128);
        var upstream = Clip(usage?.UpstreamProvider, 128);
        var finish = Clip(usage?.FinishReason, 64);
        // The policy recorded when the request was sent wins; the one stamped on the result covers providers called without a trace.
        // Only the two known names reach the column (and its CHECK); anything else is recorded as unknown (null). Nothing sent, no policy.
        var dataPolicy = handle.Provider == AiProviderKind.OpenRouter && dispatched &&
                         AiDataModes.TryParse(sentDataPolicy ?? usage?.DataPolicy, out var appliedMode)
            ? AiDataModes.Name(appliedMode) : null;
        var inputTokens = response?.InputTokens;
        var outputTokens = response?.OutputTokens;
        var totalTokens = usage?.TotalTokens;
        var reasoningTokens = usage?.ReasoningTokens;
        var cachedTokens = usage?.CachedTokens;
        var cacheWriteTokens = usage?.CacheWriteTokens;
        int? latency = latencyMs is null ? null : (int)Math.Min(latencyMs.Value, int.MaxValue);
        decimal? costValue = cost;
        // The provider reports output and reasoning totals only: the visible part is derived (a floor of 0 guards a provider that counts
        // reasoning outside the output total). Without both numbers it stays unknown.
        long? visibleTokens = outputTokens is { } output && reasoningTokens is { } thinking ? Math.Max(0, output - thinking) : null;
        bool? visibleMeasured = visibleTokens is null ? null : false;
        // A repeated generation id would violate the unique index and leave the row pending: retry once without it.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(DbTimeout);
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var id = handle.Id;
                var useGeneration = attempt == 0 ? generation : null;
                await db.Set<AiUsageCall>().Where(row => row.Id == id && row.MeteredAt == null).ExecuteUpdateAsync(update => update
                    .SetProperty(row => row.ActualModel, actualModel)
                    .SetProperty(row => row.UpstreamProvider, upstream)
                    .SetProperty(row => row.ExternalGenerationId, useGeneration)
                    .SetProperty(row => row.InputTokens, inputTokens)
                    .SetProperty(row => row.OutputTokens, outputTokens)
                    .SetProperty(row => row.TotalTokens, totalTokens)
                    .SetProperty(row => row.ReasoningTokens, reasoningTokens)
                    .SetProperty(row => row.VisibleOutputTokens, visibleTokens)
                    .SetProperty(row => row.VisibleOutputMeasured, visibleMeasured)
                    .SetProperty(row => row.CachedTokens, cachedTokens)
                    .SetProperty(row => row.CacheWriteTokens, cacheWriteTokens)
                    .SetProperty(row => row.CostUsd, costValue)
                    .SetProperty(row => row.CostStatus, status)
                    .SetProperty(row => row.ProviderOutcome, outcome)
                    .SetProperty(row => row.ValidationOutcome, validation)
                    .SetProperty(row => row.FinishReason, finish)
                    .SetProperty(row => row.ErrorCode, errorCode)
                    .SetProperty(row => row.DataPolicy, dataPolicy)
                    .SetProperty(row => row.CompletedAt, now)
                    .SetProperty(row => row.MeteredAt, now)
                    .SetProperty(row => row.LatencyMs, latency),
                    timeout.Token);
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var duplicate = exception is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } ||
                                exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
                if (attempt == 0 && duplicate && generation is not null) continue;
                logger.LogError("AI usage row {CallId} could not be finalized ({Type}); it stays pending for reconciliation.",
                    handle.Id, exception.GetType().Name);
                return;
            }
        }
    }

    /// <summary>Pending rows older than the cutoff: the dispatch outcome is lost, so cost becomes unknown (never zero).</summary>
    internal async Task<int> MarkStalePendingAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var cutoff = now - StalePending;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var pending = db.Set<AiUsageCall>().Where(row => row.ProviderOutcome == AiProviderOutcome.Pending && row.StartedAt < cutoff);
        var cloud = await pending.Where(row => row.Provider == AiProviderKind.OpenRouter).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.CostStatus, AiCostStatus.Unknown).SetProperty(row => row.ProviderOutcome, AiProviderOutcome.Unknown)
            .SetProperty(row => row.ErrorCode, "Interrupted").SetProperty(row => row.MeteredAt, now), token);
        var local = await pending.Where(row => row.Provider != AiProviderKind.OpenRouter).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.CostStatus, AiCostStatus.NotApplicable).SetProperty(row => row.ProviderOutcome, AiProviderOutcome.Unknown)
            .SetProperty(row => row.ErrorCode, "Interrupted").SetProperty(row => row.MeteredAt, now), token);
        return cloud + local;
    }

    /// <summary>
    /// Reads back the exact cost (GET /generation) of OpenRouter rows that carry a generation id. An Unknown row becomes Reconciled
    /// with the provider's value; a Reported row is never overwritten (the provider value is stored beside it and a difference is
    /// logged and visible as a discrepancy). Tokens and model are only filled where the row has none. Bounded per run.
    /// </summary>
    public async Task<AiReconcileSummary> ReconcileCostsAsync(IAiGenerationCostLookup lookup, int batchSize, TimeSpan minAge,
        TimeSpan recheckAfter, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var settledBefore = now - minAge;
        var recheckBefore = now - recheckAfter;
        var horizon = now - ReconcileHorizon;
        AiUsageCall[] candidates;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            candidates = await db.Set<AiUsageCall>().AsNoTracking()
                .Where(row => row.Provider == AiProviderKind.OpenRouter && row.ExternalGenerationId != null &&
                              row.ReconciledCostUsd == null && row.MeteredAt != null && row.MeteredAt <= settledBefore &&
                              row.StartedAt >= horizon && (row.CostStatus == AiCostStatus.Unknown || row.CostStatus == AiCostStatus.Reported) &&
                              (row.ReconcileCheckedAt == null || row.ReconcileCheckedAt <= recheckBefore))
                .OrderBy(row => row.ReconcileCheckedAt != null).ThenBy(row => row.ReconcileCheckedAt).ThenBy(row => row.StartedAt)
                .Take(batchSize).ToArrayAsync(token);
        }

        int filled = 0, confirmed = 0, mismatched = 0, notFound = 0, unavailable = 0, consecutiveUnavailable = 0;
        foreach (var row in candidates)
        {
            token.ThrowIfCancellationRequested();
            var found = await lookup.LookupAsync(row.ExternalGenerationId!, token);
            var checkedAt = clock.GetUtcNow();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var id = row.Id;
            if (found.Status != AiLookupStatus.Found || found.Details?.CostUsd is not { } cost)
            {
                if (found.Status == AiLookupStatus.NotFound) notFound++; else unavailable++;
                consecutiveUnavailable = found.Status == AiLookupStatus.Unavailable ? consecutiveUnavailable + 1 : 0;
                await db.Set<AiUsageCall>().Where(item => item.Id == id)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReconcileCheckedAt, checkedAt), token);
                // A provider outage would make every remaining row fail the same way: stop and retry on the next run.
                if (consecutiveUnavailable >= 3) break;
                continue;
            }
            consecutiveUnavailable = 0;
            var details = found.Details;
            long? inputTokens = details.InputTokens, outputTokens = details.OutputTokens, reasoningTokens = details.ReasoningTokens,
                cachedTokens = details.CachedTokens;
            var actualModel = Clip(details.ActualModel, 128);
            var upstreamProvider = Clip(details.UpstreamProvider, 128);
            if (row.CostStatus == AiCostStatus.Unknown && row.CostUsd is null)
            {
                // The visible share is derived in the same update from whatever output and reasoning figures the row ends up with.
                var outputTotal = row.OutputTokens ?? outputTokens;
                var reasoningTotal = row.ReasoningTokens ?? reasoningTokens;
                long? visible = row.VisibleOutputTokens is null && outputTotal is { } o && reasoningTotal is { } r ? Math.Max(0, o - r) : null;
                bool? visibleMeasured = visible is null ? null : false;
                var updated = await db.Set<AiUsageCall>()
                    .Where(item => item.Id == id && item.CostStatus == AiCostStatus.Unknown && item.CostUsd == null)
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(item => item.CostUsd, cost).SetProperty(item => item.ReconciledCostUsd, cost)
                        .SetProperty(item => item.CostStatus, AiCostStatus.Reconciled)
                        .SetProperty(item => item.ReconcileCheckedAt, checkedAt)
                        .SetProperty(item => item.InputTokens, item => item.InputTokens ?? inputTokens)
                        .SetProperty(item => item.OutputTokens, item => item.OutputTokens ?? outputTokens)
                        .SetProperty(item => item.ReasoningTokens, item => item.ReasoningTokens ?? reasoningTokens)
                        .SetProperty(item => item.VisibleOutputTokens, item => item.VisibleOutputTokens ?? visible)
                        .SetProperty(item => item.VisibleOutputMeasured, item => item.VisibleOutputMeasured ?? visibleMeasured)
                        .SetProperty(item => item.CachedTokens, item => item.CachedTokens ?? cachedTokens)
                        .SetProperty(item => item.ActualModel, item => item.ActualModel ?? actualModel)
                        .SetProperty(item => item.UpstreamProvider, item => item.UpstreamProvider ?? upstreamProvider), token);
                if (updated == 1) { filled++; continue; }
            }
            // Reported (or filled concurrently): keep the local value, store the provider's beside it.
            await db.Set<AiUsageCall>().Where(item => item.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.ReconciledCostUsd, cost)
                    .SetProperty(item => item.ReconcileCheckedAt, checkedAt), token);
            if (row.CostUsd is { } local && Math.Abs(local - cost) > CostTolerance)
            {
                mismatched++;
                logger.LogWarning("AI usage row {CallId}: reported cost {Reported} differs from the provider's {Provider}.",
                    id, local.ToString(CultureInfo.InvariantCulture), cost.ToString(CultureInfo.InvariantCulture));
            }
            else confirmed++;
        }
        return new AiReconcileSummary(candidates.Length, filled, confirmed, mismatched, notFound, unavailable);
    }

    internal static readonly TimeSpan ReconcileHorizon = TimeSpan.FromDays(7);
    /// <summary>Costs are numeric(28,12); anything below a hundred-millionth of a dollar is rounding, not a discrepancy.</summary>
    public const decimal CostTolerance = 0.00000001m;

    private static string? Clip(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
}

public sealed record AiReconcileSummary(int Examined, int Filled, int Confirmed, int Mismatched, int NotFound, int Unavailable);

/// <summary>Periodic maintenance of the usage ledger: stale pending rows become unknown, then rows with a generation id are reconciled against OpenRouter.</summary>
internal sealed class AiUsageReconciliationQuartzJob(AiUsageRecorder recorder, IAiGenerationCostLookup lookup,
    ILogger<AiUsageReconciliationQuartzJob> logger) : IJob
{
    public static readonly JobKey Key = new("ai-usage-reconcile", "processing-maintenance");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            if (lookup.Available)
            {
                var summary = await recorder.ReconcileCostsAsync(lookup, 25, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10), cancellationToken);
                if (summary.Mismatched > 0)
                    logger.LogWarning("{Count} AI usage row(s) with a cost that differs from the provider's.", summary.Mismatched.ToString(CultureInfo.InvariantCulture));
            }
            var marked = await recorder.MarkStalePendingAsync(cancellationToken);
            if (marked > 0) logger.LogWarning("{Count} stale pending AI usage row(s) marked unknown.", marked.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("AI usage reconciliation failed ({Type}).", exception.GetType().Name);
        }
    }
}
