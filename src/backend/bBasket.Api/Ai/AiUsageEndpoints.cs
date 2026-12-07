using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

namespace bBasket.Api.Ai;

/// <summary>
/// Admin reporting over the technical AI usage ledger (OR06). Money is returned as JSON numbers (System.Text.Json decimal,
/// exact up to 12 decimals); totals are summed in SQL without per-row rounding. Only "known" cost (Reported + Reconciled)
/// is summed: unknown/pending calls are counted separately and never contribute zero. No prompt, response or workspace data.
/// </summary>
internal static class AiUsageEndpoints
{
    private const int MaxRangeDays = 366;

    public static void MapAiUsage(this RouteGroupBuilder api)
    {
        var usage = api.MapGroup("/admin/ai/usage").RequireAuthorization(BasketPolicies.AiConfigurationAdmin)
            .WithTags("AI usage").AddEndpointFilter(HandleErrorAsync);
        usage.MapGet("/summary", SummaryAsync).WithSummary("KPIs and cost coverage for the period.")
            .Produces<SummaryDto>().ProducesProblem(400).ProducesProblem(403).WithFilterQuery();
        usage.MapGet("/by-model", ByModelAsync).WithSummary("Breakdown by provider and actual (else requested) model.")
            .Produces<ModelRow[]>().ProducesProblem(400).ProducesProblem(403).WithFilterQuery();
        usage.MapGet("/by-specialist", BySpecialistAsync).WithSummary("Breakdown by specialist (phase).")
            .Produces<SpecialistRow[]>().ProducesProblem(400).ProducesProblem(403).WithFilterQuery();
        usage.MapGet("/timeseries", TimeSeriesAsync).WithSummary("Daily series (granularity=day) in the requested timezone.")
            .Produces<DayRow[]>().ProducesProblem(400).ProducesProblem(403)
            .WithFilterQuery(Query("granularity", "Only \"day\" is supported (default day).", ["day"]));
        usage.MapGet("/calls", CallsAsync).WithSummary("Sanitized call detail, keyset-paginated by StartedAt desc, Id desc.")
            .Produces<CallsPage>().ProducesProblem(400).ProducesProblem(403)
            .WithFilterQuery(Query("limit", "Page size 1-200 (default 50).", null, JsonSchemaType.Integer),
                Query("cursor", "Opaque cursor from the previous page's nextCursor."));
        usage.MapGet("/budget", GetBudgetAsync).WithSummary("Local monthly budget status.")
            .Produces<BudgetDto>().ProducesProblem(403);
        usage.MapPut("/budget", PutBudgetAsync).WithSummary("Replace the local monthly budget; If-Match with the current version.")
            .Produces<BudgetDto>().Accepts<SaveBudget>("application/json")
            .ProducesProblem(400).ProducesProblem(403).ProducesProblem(412).ProducesProblem(428);
        usage.MapPost("/reconcile", ReconcileAsync).Produces<ReconcileDto>().ProducesProblem(403).ProducesProblem(409)
            .WithSummary("Read back the exact cost (GET /generation) of recent OpenRouter calls now; never overwrites a reported cost.");
        usage.MapGet("/openrouter-key", KeyStatusAsync).Produces<KeyStatusDto>().ProducesProblem(403).ProducesProblem(409).ProducesProblem(503)
            .WithSummary("Consumption and limit of the deployment's OpenRouter key (GET /key); the key itself is never returned.");
    }

    private sealed record ReconcileDto(int Examined, int Filled, int Confirmed, int Mismatched, int NotFound, int Unavailable);
    private sealed record KeyStatusDto(decimal? UsageUsd, decimal? UsageDailyUsd, decimal? UsageMonthlyUsd, decimal? LimitUsd,
        decimal? LimitRemainingUsd, bool? IsFreeTier);

    private static async Task<IResult> ReconcileAsync(AiUsageRecorder recorder, IAiGenerationCostLookup lookup, CancellationToken token)
    {
        if (!lookup.Available) throw new UsageQueryException(409, "provider_unavailable");
        // Explicit admin action: no minimum age and no recheck delay; bounded to one batch.
        var summary = await recorder.ReconcileCostsAsync(lookup, 100, TimeSpan.Zero, TimeSpan.Zero, token);
        return TypedResults.Ok(new ReconcileDto(summary.Examined, summary.Filled, summary.Confirmed, summary.Mismatched,
            summary.NotFound, summary.Unavailable));
    }

    private static async Task<IResult> KeyStatusAsync(IAiGenerationCostLookup lookup, CancellationToken token)
    {
        if (!lookup.Available) throw new UsageQueryException(409, "provider_unavailable");
        var status = await lookup.GetKeyStatusAsync(token) ?? throw new UsageQueryException(503, "key_status_unavailable");
        return TypedResults.Ok(new KeyStatusDto(status.UsageUsd, status.UsageDailyUsd, status.UsageMonthlyUsd, status.LimitUsd,
            status.LimitRemainingUsd, status.IsFreeTier));
    }

    private sealed record QueryDoc(string Name, string Description, string[]? Values, JsonSchemaType Type);

    private static QueryDoc Query(string name, string description, string[]? values = null, JsonSchemaType type = JsonSchemaType.String)
        => new(name, description, values, type);

    private static readonly QueryDoc[] FilterQuery =
    [
        Query("from", "Inclusive start: yyyy-MM-dd (midnight in tz) or ISO instant. Default: to minus 30 days."),
        Query("to", "Exclusive end: yyyy-MM-dd (midnight in tz) or ISO instant. Default: now. Range max 366 days."),
        Query("tz", "IANA/Windows time zone id (default UTC)."),
        Query("provider", "Provider kind (case-insensitive)."),
        Query("model", "Actual or requested model, max 128 characters."),
        Query("specialist", "Specialist (phase), case-insensitive."),
        Query("outcome", "Call outcome filter.", ["succeeded", "failed", "pending", "notdispatched"]),
        Query("costStatus", "Cost status, case-insensitive."),
        Query("includeFake", "Include fake-provider calls (default false).", null, JsonSchemaType.Boolean)
    ];

    private static RouteHandlerBuilder WithFilterQuery(this RouteHandlerBuilder builder, params QueryDoc[] extra)
        => builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            foreach (var doc in FilterQuery.Concat(extra))
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = doc.Name, In = ParameterLocation.Query, Description = doc.Description,
                    Schema = new OpenApiSchema
                    {
                        Type = doc.Type,
                        Enum = doc.Values?.Select(value => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(value)!).ToList()
                    }
                });
            return Task.CompletedTask;
        });
    // ---- filters -------------------------------------------------------------------------------------------------

    private sealed record Filter(DateTimeOffset From, DateTimeOffset To, TimeZoneInfo Zone, string ZoneId, AiProviderKind? Provider,
        string? Model, AiSpecialist? Specialist, string? Outcome, AiCostStatus? CostStatus, bool IncludeFake);

    private sealed class UsageQueryException(int status, string code) : Exception
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
    }

    private static Filter ParseFilter(HttpRequest request, TimeProvider clock)
    {
        var query = request.Query;
        string? Value(string name) => query.TryGetValue(name, out var values) && values.Count == 1 && !string.IsNullOrWhiteSpace(values[0])
            ? values[0]!.Trim() : null;
        TEnum? Enum<TEnum>(string name) where TEnum : struct, Enum
            => Value(name) is { } text ? System.Enum.TryParse<TEnum>(text, true, out var parsed) && System.Enum.IsDefined(parsed)
                ? parsed : throw new UsageQueryException(400, $"invalid_{name}") : null;

        var zoneId = Value("tz") ?? "UTC";
        TimeZoneInfo zone;
        try { zone = zoneId == "UTC" ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new UsageQueryException(400, "invalid_tz"); }

        var now = clock.GetUtcNow();
        var to = Value("to") is { } toText ? ParseBound(toText, zone, "invalid_to") : now;
        var from = Value("from") is { } fromText ? ParseBound(fromText, zone, "invalid_from") : to.AddDays(-30);
        if (from >= to) throw new UsageQueryException(400, "invalid_range");
        if (to - from > TimeSpan.FromDays(MaxRangeDays)) throw new UsageQueryException(400, "range_too_large");

        var outcome = Value("outcome")?.ToLowerInvariant();
        if (outcome is not (null or "succeeded" or "failed" or "pending" or "notdispatched"))
            throw new UsageQueryException(400, "invalid_outcome");
        var includeFake = Value("includeFake") is { } fake
            ? bool.TryParse(fake, out var flag) ? flag : throw new UsageQueryException(400, "invalid_includeFake") : false;
        var model = Value("model");
        if (model is { Length: > 128 }) throw new UsageQueryException(400, "invalid_model");
        return new Filter(from, to, zone, zoneId, Enum<AiProviderKind>("provider"), model, Enum<AiSpecialist>("specialist"),
            outcome, Enum<AiCostStatus>("costStatus"), includeFake);
    }

    /// <summary>Date-only bounds are midnight in the requested zone; anything else is an ISO instant (UTC when no offset).</summary>
    private static DateTimeOffset ParseBound(string text, TimeZoneInfo zone, string code)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return LocalMidnight(date, zone);
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant))
            return instant;
        throw new UsageQueryException(400, code);
    }

    private static DateTimeOffset LocalMidnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static IQueryable<AiUsageCall> Apply(BasketDbContext db, Filter filter)
    {
        var from = filter.From;
        var to = filter.To;
        var rows = db.Set<AiUsageCall>().AsNoTracking().Where(row => row.StartedAt >= from && row.StartedAt < to);
        if (!filter.IncludeFake) rows = rows.Where(row => row.Provider != AiProviderKind.Fake);
        if (filter.Provider is { } provider) rows = rows.Where(row => row.Provider == provider);
        if (filter.Specialist is { } specialist) rows = rows.Where(row => row.Specialist == specialist);
        if (filter.CostStatus is { } status) rows = rows.Where(row => row.CostStatus == status);
        if (filter.Model is { } model) rows = rows.Where(row => row.ActualModel == model || row.RequestedModel == model);
        return filter.Outcome switch
        {
            "succeeded" => rows.Where(row => row.ProviderOutcome == AiProviderOutcome.Succeeded && row.ValidationOutcome == "Validated"),
            "failed" => rows.Where(row => row.ProviderOutcome == AiProviderOutcome.Failed || row.ProviderOutcome == AiProviderOutcome.Unknown ||
                (row.ProviderOutcome == AiProviderOutcome.Succeeded && (row.ValidationOutcome == null || row.ValidationOutcome != "Validated"))),
            "pending" => rows.Where(row => row.ProviderOutcome == AiProviderOutcome.Pending),
            "notdispatched" => rows.Where(row => row.ProviderOutcome == AiProviderOutcome.NotDispatched),
            _ => rows
        };
    }

    /// <summary>One flat, countable view of a ledger row. Dispatched = every row but audited refusals (NotDispatched).</summary>
    private sealed class Fact
    {
        public AiProviderKind Provider { get; init; }
        public string Model { get; init; } = "";
        public string RequestedModel { get; init; } = "";
        public AiSpecialist Specialist { get; init; }
        public AiOperationKind Kind { get; init; }
        public Guid OperationId { get; init; }
        public DateTime Day { get; init; }
        public int Dispatched { get; init; }
        public int Succeeded { get; init; }
        public int Failed { get; init; }
        public int Pending { get; init; }
        public int UnknownCost { get; init; }
        public int NoTokens { get; init; }
        public long? Input { get; init; }
        public long? Output { get; init; }
        public long? Cached { get; init; }
        public long? Reasoning { get; init; }
        public decimal? Known { get; init; }
    }

    private static IQueryable<Fact> Facts(IQueryable<AiUsageCall> source, string zone) => AiUsageQueries.WithLocalDay(source, zone).Select(item => new Fact
    {
        Provider = item.Row.Provider,
        Model = item.Row.ActualModel ?? item.Row.RequestedModel,
        RequestedModel = item.Row.RequestedModel,
        Specialist = item.Row.Specialist,
        Kind = item.Row.OperationKind,
        OperationId = item.Row.OperationId,
        Day = item.Day,
        Dispatched = item.Row.ProviderOutcome == AiProviderOutcome.NotDispatched ? 0 : 1,
        Succeeded = item.Row.ProviderOutcome == AiProviderOutcome.Succeeded && item.Row.ValidationOutcome == "Validated" ? 1 : 0,
        Failed = item.Row.ProviderOutcome == AiProviderOutcome.Failed || item.Row.ProviderOutcome == AiProviderOutcome.Unknown ||
                 (item.Row.ProviderOutcome == AiProviderOutcome.Succeeded &&
                  (item.Row.ValidationOutcome == null || item.Row.ValidationOutcome != "Validated")) ? 1 : 0,
        Pending = item.Row.ProviderOutcome == AiProviderOutcome.Pending ? 1 : 0,
        UnknownCost = item.Row.CostStatus == AiCostStatus.Unknown ? 1 : 0,
        NoTokens = item.Row.ProviderOutcome != AiProviderOutcome.NotDispatched && item.Row.InputTokens == null &&
                   item.Row.OutputTokens == null ? 1 : 0,
        Input = item.Row.InputTokens,
        Output = item.Row.OutputTokens,
        Cached = item.Row.CachedTokens,
        Reasoning = item.Row.ReasoningTokens,
        Known = item.Row.CostStatus == AiCostStatus.Reported || item.Row.CostStatus == AiCostStatus.Reconciled ? item.Row.CostUsd : null
    });
    // ---- responses -----------------------------------------------------------------------------------------------

    private sealed record Totals(int Calls, int Succeeded, int Failed, int Pending, int Unknown, int NoTokens, long Input, long Output,
        long Cached, long Reasoning, decimal Known);

    private sealed record SummaryDto(DateTimeOffset From, DateTimeOffset To, string Timezone, bool IncludesFake, decimal KnownCostUsd,
        int Calls, int SucceededCalls, int FailedCalls, int NotDispatchedCalls, int PendingCalls, int UnknownCostCalls,
        int CallsWithoutTokens, long InputTokens, long OutputTokens, long CachedTokens, long ReasoningTokens,
        double? AvgLatencyMs, int? P50LatencyMs, int? P95LatencyMs, int ReceiptJobs, decimal? AvgKnownCostPerReceiptJobUsd,
        int NutritionJobs, decimal? AvgKnownCostPerNutritionJobUsd, BudgetDto Budget);
    private sealed record BudgetDto(bool Enabled, decimal LimitUsd, int WarnPercent, long Version, decimal MonthSpentUsd, string State);
    private sealed record ModelRow(string Provider, string Model, string RequestedModel, int Calls, int Succeeded, int Errors,
        int UnknownCostCalls, long InputTokens, long OutputTokens, long CachedTokens, long ReasoningTokens, decimal KnownCostUsd,
        decimal? AvgKnownCostUsd);
    private sealed record SpecialistRow(string Specialist, int Calls, int Succeeded, int Errors, int UnknownCostCalls, long InputTokens,
        long OutputTokens, decimal KnownCostUsd, decimal? AvgKnownCostUsd);
    private sealed record DayRow(string Day, int Calls, int Succeeded, int Failed, int UnknownCostCalls, long InputTokens,
        long OutputTokens, decimal KnownCostUsd);
    private sealed record CallDto(Guid Id, string OperationKind, Guid OperationId, int? Attempt, string Specialist, string Provider,
        string RequestedModel, string? ActualModel, string? UpstreamProvider, string? ExternalGenerationId, long? InputTokens,
        long? OutputTokens, long? TotalTokens, long? ReasoningTokens, long? CachedTokens, long? CacheWriteTokens, decimal? CostUsd,
        string CostStatus, string ProviderOutcome, string? ValidationOutcome, string? FinishReason, string? ErrorCode,
        DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, int? LatencyMs, decimal? ReconciledCostUsd = null,
        decimal? CostDiscrepancyUsd = null, string? DataPolicy = null, int? MaxOutputTokensRequested = null, string? ReasoningRequested = null,
        long? VisibleOutputTokens = null, bool? VisibleOutputMeasured = null);
    private sealed record CallsPage(CallDto[] Items, string? NextCursor);

    // ---- handlers ------------------------------------------------------------------------------------------------

    private static async Task<IResult> SummaryAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
    {
        var filter = ParseFilter(http.Request, clock);
        var rows = Apply(db, filter);
        var facts = Facts(rows, filter.ZoneId);
        var totals = await facts.GroupBy(_ => 1).Select(group => new Totals(group.Sum(x => x.Dispatched), group.Sum(x => x.Succeeded),
            group.Sum(x => x.Failed), group.Sum(x => x.Pending), group.Sum(x => x.UnknownCost), group.Sum(x => x.NoTokens),
            group.Sum(x => x.Input ?? 0), group.Sum(x => x.Output ?? 0), group.Sum(x => x.Cached ?? 0), group.Sum(x => x.Reasoning ?? 0),
            group.Sum(x => x.Known ?? 0m))).FirstOrDefaultAsync(token) ?? new Totals(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0m);
        var notDispatched = await rows.CountAsync(row => row.ProviderOutcome == AiProviderOutcome.NotDispatched, token);

        // Nearest-rank percentiles over dispatched calls with a measured latency, ordered and counted in SQL.
        var latencies = rows.Where(row => row.LatencyMs != null).Select(row => row.LatencyMs!.Value);
        var measured = await latencies.CountAsync(token);
        double? average = measured == 0 ? null : await latencies.AverageAsync(value => (double)value, token);
        async Task<int?> Percentile(double fraction)
            => measured == 0 ? null : await latencies.OrderBy(value => value)
                .Skip(Math.Max((int)Math.Ceiling(fraction * measured) - 1, 0)).Take(1).Cast<int?>().FirstOrDefaultAsync(token);
        var p50 = await Percentile(0.5);
        var p95 = await Percentile(0.95);

        var receipt = await OperationTotalsAsync(facts, AiOperationKind.ReceiptJob, token);
        var nutrition = await OperationTotalsAsync(facts, AiOperationKind.NutritionJob, token);
        var budget = await AiUsageBudgetStore.GetAsync(db, clock.GetUtcNow(), token);
        return TypedResults.Ok(new SummaryDto(filter.From, filter.To, filter.ZoneId, filter.IncludeFake, totals.Known, totals.Calls,
            totals.Succeeded, totals.Failed, notDispatched, totals.Pending, totals.Unknown, totals.NoTokens, totals.Input, totals.Output,
            totals.Cached, totals.Reasoning, average, p50, p95, receipt.Operations, receipt.Average, nutrition.Operations, nutrition.Average,
            ToDto(budget)));
    }

    private static async Task<(int Operations, decimal? Average)> OperationTotalsAsync(IQueryable<Fact> facts, AiOperationKind kind,
        CancellationToken token)
    {
        var scoped = facts.Where(x => x.Kind == kind && x.Dispatched == 1);
        var operations = await scoped.Select(x => x.OperationId).Distinct().CountAsync(token);
        if (operations == 0) return (0, null);
        var known = await scoped.SumAsync(x => x.Known ?? 0m, token);
        return (operations, known / operations);
    }

    private static async Task<IResult> ByModelAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
    {
        var filter = ParseFilter(http.Request, clock);
        var groups = await Facts(Apply(db, filter), filter.ZoneId).Where(x => x.Dispatched == 1)
            .GroupBy(x => new { x.Provider, x.Model })
            .Select(group => new
            {
                group.Key.Provider, group.Key.Model, Requested = group.Max(x => x.RequestedModel) ?? "", Calls = group.Count(),
                Succeeded = group.Sum(x => x.Succeeded), Errors = group.Sum(x => x.Failed), Unknown = group.Sum(x => x.UnknownCost),
                Input = group.Sum(x => x.Input ?? 0), Output = group.Sum(x => x.Output ?? 0), Cached = group.Sum(x => x.Cached ?? 0),
                Reasoning = group.Sum(x => x.Reasoning ?? 0), Known = group.Sum(x => x.Known ?? 0m),
                Priced = group.Count(x => x.Known != null)
            })
            .OrderByDescending(group => group.Known).ThenBy(group => group.Provider).ThenBy(group => group.Model).ToListAsync(token);
        return TypedResults.Ok(groups.Select(group => new ModelRow(group.Provider.ToString(), group.Model, group.Requested, group.Calls,
            group.Succeeded, group.Errors, group.Unknown, group.Input, group.Output, group.Cached, group.Reasoning, group.Known,
            group.Priced == 0 ? null : group.Known / group.Priced)).ToArray());
    }

    private static async Task<IResult> BySpecialistAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
    {
        var filter = ParseFilter(http.Request, clock);
        var groups = await Facts(Apply(db, filter), filter.ZoneId).Where(x => x.Dispatched == 1)
            .GroupBy(x => x.Specialist)
            .Select(group => new
            {
                Specialist = group.Key, Calls = group.Count(), Succeeded = group.Sum(x => x.Succeeded), Errors = group.Sum(x => x.Failed),
                Unknown = group.Sum(x => x.UnknownCost), Input = group.Sum(x => x.Input ?? 0), Output = group.Sum(x => x.Output ?? 0),
                Known = group.Sum(x => x.Known ?? 0m), Priced = group.Count(x => x.Known != null)
            })
            .OrderBy(group => group.Specialist).ToListAsync(token);
        return TypedResults.Ok(groups.Select(group => new SpecialistRow(group.Specialist.ToString(), group.Calls, group.Succeeded,
            group.Errors, group.Unknown, group.Input, group.Output, group.Known,
            group.Priced == 0 ? null : group.Known / group.Priced)).ToArray());
    }

    private static async Task<IResult> TimeSeriesAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (http.Request.Query.TryGetValue("granularity", out var granularity) && granularity.ToString() != "day")
            throw new UsageQueryException(400, "invalid_granularity");
        var filter = ParseFilter(http.Request, clock);
        var found = (await Facts(Apply(db, filter), filter.ZoneId).Where(x => x.Dispatched == 1).GroupBy(x => x.Day)
            .Select(group => new
            {
                Day = group.Key, Calls = group.Count(), Succeeded = group.Sum(x => x.Succeeded), Failed = group.Sum(x => x.Failed),
                Unknown = group.Sum(x => x.UnknownCost), Input = group.Sum(x => x.Input ?? 0), Output = group.Sum(x => x.Output ?? 0),
                Known = group.Sum(x => x.Known ?? 0m)
            }).ToListAsync(token)).ToDictionary(row => DateOnly.FromDateTime(row.Day));

        // Dense series: every local day of the range, zero rows included (zero calls, not unknown cost).
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(filter.From, filter.Zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(filter.To.AddTicks(-1), filter.Zone).DateTime);
        var days = new List<DayRow>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            var label = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            days.Add(found.TryGetValue(day, out var row)
                ? new DayRow(label, row.Calls, row.Succeeded, row.Failed, row.Unknown, row.Input, row.Output, row.Known)
                : new DayRow(label, 0, 0, 0, 0, 0, 0, 0m));
        }
        return TypedResults.Ok(days);
    }

    private static async Task<IResult> CallsAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
    {
        var filter = ParseFilter(http.Request, clock);
        var limit = 50;
        if (http.Request.Query.TryGetValue("limit", out var limitText) &&
            (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 200))
            throw new UsageQueryException(400, "invalid_limit");
        var rows = Apply(db, filter);
        if (http.Request.Query.TryGetValue("cursor", out var cursorText) && !string.IsNullOrEmpty(cursorText))
        {
            var (startedAt, id) = DecodeCursor(cursorText!);
            rows = rows.Where(row => row.StartedAt < startedAt || (row.StartedAt == startedAt && row.Id.CompareTo(id) < 0));
        }
        var page = await rows.OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.Id).Take(limit + 1)
            .Select(row => new
            {
                row.Id, row.OperationKind, row.OperationId, row.Attempt, row.Specialist, row.Provider, row.RequestedModel, row.ActualModel,
                row.UpstreamProvider, row.ExternalGenerationId, row.InputTokens, row.OutputTokens, row.TotalTokens, row.ReasoningTokens,
                row.CachedTokens, row.CacheWriteTokens, row.CostUsd, row.CostStatus, row.ProviderOutcome, row.ValidationOutcome,
                row.FinishReason, row.ErrorCode, row.StartedAt, row.CompletedAt, row.LatencyMs, row.ReconciledCostUsd, row.DataPolicy,
                row.MaxOutputTokensRequested, row.ReasoningRequested, row.VisibleOutputTokens, row.VisibleOutputMeasured
            }).ToListAsync(token);
        var items = page.Take(limit).Select(row => new CallDto(row.Id, row.OperationKind.ToString(), row.OperationId, row.Attempt,
            row.Specialist.ToString(), row.Provider.ToString(), row.RequestedModel, row.ActualModel, row.UpstreamProvider,
            row.ExternalGenerationId, row.InputTokens, row.OutputTokens, row.TotalTokens, row.ReasoningTokens, row.CachedTokens,
            row.CacheWriteTokens, row.CostUsd, row.CostStatus.ToString(), row.ProviderOutcome.ToString(), row.ValidationOutcome,
            row.FinishReason, row.ErrorCode, row.StartedAt, row.CompletedAt, row.LatencyMs, row.ReconciledCostUsd,
            row.CostStatus == AiCostStatus.Reported && row.CostUsd is { } local && row.ReconciledCostUsd is { } remote
                ? Math.Abs(remote - local) > AiUsageRecorder.CostTolerance ? remote - local : 0m : null, row.DataPolicy,
            row.MaxOutputTokensRequested, row.ReasoningRequested, row.VisibleOutputTokens, row.VisibleOutputMeasured)).ToArray();
        var next = page.Count > limit ? EncodeCursor(items[^1].StartedAt, items[^1].Id) : null;
        return TypedResults.Ok(new CallsPage(items, next));
    }

    private static string EncodeCursor(DateTimeOffset startedAt, Guid id)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{startedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{id:N}"))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static (DateTimeOffset StartedAt, Guid Id) DecodeCursor(string cursor)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('|');
            return (new DateTimeOffset(long.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture), TimeSpan.Zero),
                Guid.ParseExact(parts[1], "N"));
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            throw new UsageQueryException(400, "invalid_cursor");
        }
    }

    private static BudgetDto ToDto(AiBudgetStatus status)
        => new(status.Enabled, status.LimitUsd, status.WarnPercent, status.Version, status.MonthSpentUsd, status.State);

    private static IResult BudgetResult(AiBudgetStatus status, HttpContext http)
    {
        http.Response.Headers.ETag = $"\"{status.Version.ToString(CultureInfo.InvariantCulture)}\"";
        return TypedResults.Ok(ToDto(status));
    }

    private static async Task<IResult> GetBudgetAsync(HttpContext http, BasketDbContext db, TimeProvider clock, CancellationToken token)
        => BudgetResult(await AiUsageBudgetStore.GetAsync(db, clock.GetUtcNow(), token), http);

    private static async Task<IResult> PutBudgetAsync(SaveBudget? request, HttpContext http, BasketDbContext db, TimeProvider clock,
        CancellationToken token)
    {
        if (request is not { LimitUsd: >= 0 and <= 1_000_000_000m, Enabled: not null } ||
            (request.WarnPercent ?? 80) is < 1 or > 100)
            throw new UsageQueryException(400, "invalid_budget");
        var state = IfMatchHeader.Read(http.Request, out var version);
        if (state == IfMatchState.Missing) throw new UsageQueryException(428, "if_match_required");
        if (state == IfMatchState.Invalid) throw new UsageQueryException(400, "invalid_if_match");
        var now = clock.GetUtcNow();
        if (!await AiUsageBudgetStore.SaveAsync(db, request.LimitUsd.Value, request.WarnPercent ?? 80, request.Enabled.Value, version, now, token))
            throw new UsageQueryException(412, "budget_version_mismatch");
        return BudgetResult(await AiUsageBudgetStore.GetAsync(db, now, token), http);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveBudget(decimal? LimitUsd, int? WarnPercent, bool? Enabled);

    private static async ValueTask<object?> HandleErrorAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return await next(context); }
        catch (UsageQueryException exception)
        {
            return TypedResults.Problem(statusCode: exception.Status,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
    }
}
