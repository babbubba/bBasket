using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Harness metering (OR03): a disposable migrated database, scripted providers, no network.</summary>
public sealed class AiUsageLedgerTests(UsageDatabase db) : IClassFixture<UsageDatabase>
{
    private const string Receipt = """
        {"facts":{"merchant":null,"legalName":null,"vatNumber":null,"address":null,"date":null,"time":null,"number":null,
                  "currency":null,"total":{"refs":["L001"],"token":"N001"}},
         "events":[{"kind":"Item","refs":["L001"],"amount":"N001","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null}]}
        """;
    private static readonly AiInput Text = new("SYNTHETIC INPUT", []);

    private static AiModelPin PinFor(AiProviderKind provider)
        => new(AiSpecialist.ReceiptExtractor, provider, "synthetic", "vendor/requested", true, AiContracts.Receipt.Version);

    private static AiUsageMetadata Usage(decimal? cost, string? generation = "gen-" + "x") => new("vendor/actual", "UpstreamCo", generation,
        TotalTokens: 150, ReasoningTokens: 20, CachedTokens: 10, CacheWriteTokens: 5, CostUsd: cost, FinishReason: "stop");

    [PostgresFact]
    public async Task Pending_row_is_durable_before_dispatch_and_success_records_reported_cost()
    {
        var operation = Guid.NewGuid();
        AiUsageCall? seen = null;
        var provider = new Scripted(async (_, _) =>
        {
            seen = (await db.RowsAsync(operation)).Single();
            return new AiProviderResult(Receipt, null, 100, 50, Usage(0.000123m, "gen-" + operation));
        });
        var result = await db.Harness(provider).RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, default);

        Assert.Null(result.Failure);
        Assert.Equal((AiCostStatus.Pending, AiProviderOutcome.Pending), (seen!.CostStatus, seen.ProviderOutcome));
        Assert.Null(seen.CostUsd);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiOperationKind.Direct, AiCostStatus.Reported, AiProviderOutcome.Succeeded, "Validated"),
            (row.OperationKind, row.CostStatus, row.ProviderOutcome, row.ValidationOutcome));
        Assert.Equal(0.000123m, row.CostUsd);
        Assert.Equal(("vendor/requested", "vendor/actual", "UpstreamCo", "gen-" + operation, "stop"),
            (row.RequestedModel, row.ActualModel, row.UpstreamProvider, row.ExternalGenerationId, row.FinishReason));
        Assert.Equal((100L, 50L, 150L, 20L, 10L, 5L), (row.InputTokens, row.OutputTokens, row.TotalTokens, row.ReasoningTokens,
            row.CachedTokens, row.CacheWriteTokens));
        Assert.NotNull(row.MeteredAt);
        Assert.NotNull(row.LatencyMs);
        Assert.Equal(AiContracts.Receipt.Version, row.ContractVersion);
    }

    [PostgresFact]
    public async Task Explicit_zero_cost_is_reported_but_missing_cost_is_unknown()
    {
        var free = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var harness = db.Harness(new Scripted((request, _) => Task.FromResult(new AiProviderResult(Receipt, null, 10, 5,
            Usage(request.CorrelationId == free ? 0m : null, generation: null)))));
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), free, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), missing, Text, default);

        var zero = Assert.Single(await db.RowsAsync(free));
        Assert.Equal((AiCostStatus.Reported, 0m), (zero.CostStatus, zero.CostUsd));
        var unknown = Assert.Single(await db.RowsAsync(missing));
        Assert.Equal(AiCostStatus.Unknown, unknown.CostStatus);
        Assert.Null(unknown.CostUsd);
    }

    [PostgresFact]
    public async Task Schema_invalid_answer_still_records_the_cost_with_its_validation_outcome()
    {
        var operation = Guid.NewGuid();
        var harness = db.Harness(new Scripted((_, _) => Task.FromResult(new AiProviderResult("{}", null, 10, 5, Usage(0.5m, null)))));
        var result = await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, default);

        Assert.Equal(AiFailureCode.InvalidSchema, result.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiCostStatus.Reported, 0.5m, AiProviderOutcome.Succeeded, "InvalidSchema", "InvalidSchema"),
            (row.CostStatus, row.CostUsd, row.ProviderOutcome, row.ValidationOutcome, row.ErrorCode));
    }

    [PostgresFact]
    public async Task Truncated_answer_keeps_usage_tokens_and_cost()
    {
        var operation = Guid.NewGuid();
        var harness = db.Harness(new Scripted((_, _) => Task.FromResult(AiProviderResult.Failed(
            new AiFailure(AiFailureCode.Truncated), 10, 4096, Usage(0.02m, null)))));
        var result = await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, default);

        Assert.Equal(AiFailureCode.Truncated, result.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiProviderOutcome.Failed, AiCostStatus.Reported, 0.02m, 4096L, "Truncated"),
            (row.ProviderOutcome, row.CostStatus, row.CostUsd, row.OutputTokens, row.ErrorCode));
        Assert.Null(row.ValidationOutcome);
    }

    [PostgresFact]
    public async Task Each_retry_is_its_own_row()
    {
        var operation = Guid.NewGuid();
        var harness = db.Harness(new Scripted((_, _) => Task.FromResult(new AiProviderResult(Receipt, null, 1, 1, Usage(0.001m, null)))));
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, default);

        var rows = await db.RowsAsync(operation);
        Assert.Equal(2, rows.Length);
        Assert.NotEqual(rows[0].Id, rows[1].Id);
    }

    [PostgresFact]
    public async Task Cancellation_after_dispatch_leaves_cost_unknown_never_zero()
    {
        var operation = Guid.NewGuid();
        using var cancel = new CancellationTokenSource();
        var provider = new Scripted(async (_, token) =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
            return default!;
        });
        var result = await db.Harness(provider).RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), operation, Text, cancel.Token);

        Assert.Equal(AiFailureCode.Cancelled, result.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiCostStatus.Unknown, AiProviderOutcome.Unknown, "Cancelled"), (row.CostStatus, row.ProviderOutcome, row.ErrorCode));
        Assert.Null(row.CostUsd);
        Assert.Null(row.ExternalGenerationId);
        Assert.NotNull(row.MeteredAt);
    }

    [PostgresFact]
    public async Task Ledger_write_failure_blocks_the_dispatch()
    {
        var provider = new Scripted((_, _) => Task.FromResult(new AiProviderResult(Receipt, null, 1, 1)));
        var broken = UsageDatabase.BrokenHarness(provider);
        var result = await broken.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), Guid.NewGuid(), Text, default);

        Assert.Equal(0, provider.Calls);
        Assert.Equal(AiFailureCode.Unavailable, result.Failure?.Code);
        Assert.True(result.Failure!.Transient);
    }

    [PostgresFact]
    public async Task Sparky_and_fake_calls_are_metered_without_a_monetary_cost()
    {
        var sparky = Guid.NewGuid();
        var fake = Guid.NewGuid();
        var harness = db.Harness(new Scripted((_, _) => Task.FromResult(new AiProviderResult(Receipt, null, 7, 3, Usage(9m, null)))));
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.Sparky), sparky, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.Fake), fake, Text, default);

        var local = Assert.Single(await db.RowsAsync(sparky));
        Assert.Equal((AiCostStatus.NotApplicable, 7L, AiProviderKind.Sparky), (local.CostStatus, local.InputTokens, local.Provider));
        Assert.Null(local.CostUsd);
        var simulated = Assert.Single(await db.RowsAsync(fake));
        Assert.Equal((AiCostStatus.NotApplicable, AiProviderKind.Fake), (simulated.CostStatus, simulated.Provider));
        Assert.Null(simulated.CostUsd);
    }

    [PostgresFact]
    public async Task The_policy_the_provider_applied_is_recorded_for_openrouter_only_and_unknown_values_are_dropped()
    {
        var permissive = Guid.NewGuid();
        var odd = Guid.NewGuid();
        var local = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var harness = db.Harness(new Scripted((request, _) => Task.FromResult(new AiProviderResult(Receipt, null, 10, 5,
            request.CorrelationId == permissive ? Usage(0.1m, null) with { DataPolicy = "permissive" }
            : request.CorrelationId == odd ? Usage(0.1m, null) with { DataPolicy = "maybe" }
            : request.CorrelationId == local ? Usage(null, null) with { DataPolicy = "permissive" }
            : null))));
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), permissive, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), odd, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.Sparky), local, Text, default);
        await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), missing, Text, default);

        Assert.Equal("permissive", Assert.Single(await db.RowsAsync(permissive)).DataPolicy);
        Assert.Null(Assert.Single(await db.RowsAsync(odd)).DataPolicy);
        Assert.Null(Assert.Single(await db.RowsAsync(local)).DataPolicy);
        Assert.Null(Assert.Single(await db.RowsAsync(missing)).DataPolicy);
    }

    [PostgresFact]
    public async Task A_real_openrouter_call_stores_the_policy_its_request_carried()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var reply = JsonSerializer.Serialize(new
        {
            id = "gen-" + first, model = "vendor/requested", provider = "UpstreamCo",
            choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = Receipt } } },
            usage = new { prompt_tokens = 10, completion_tokens = 5, total_tokens = 15, cost = 0.001 }
        });
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, reply));
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-not-real", 1, 1, AiDataMode.Permissive);
        var harness = db.Harness(new OpenRouterProvider(new HttpClient(handler), () => connection));

        Assert.Null((await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), first, Text, default)).Failure);
        connection = connection with { Version = 2, DataMode = AiDataMode.Protected };
        handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.OK, reply.Replace("gen-" + first, "gen-" + second, StringComparison.Ordinal));
        Assert.Null((await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), second, Text, default)).Failure);

        using (var sent = JsonDocument.Parse(handler.Requests[0].Body))
        {
            var provider = sent.RootElement.GetProperty("provider");
            Assert.Equal(("allow", false, false, true), (provider.GetProperty("data_collection").GetString(), provider.GetProperty("zdr").GetBoolean(),
                provider.GetProperty("allow_fallbacks").GetBoolean(), provider.GetProperty("require_parameters").GetBoolean()));
        }
        Assert.Equal("permissive", Assert.Single(await db.RowsAsync(first)).DataPolicy);
        Assert.Equal("protected", Assert.Single(await db.RowsAsync(second)).DataPolicy);
    }

    [PostgresFact]
    public async Task A_call_cancelled_after_it_left_records_the_policy_it_was_sent_with_and_a_call_never_sent_records_none()
    {
        var sent = Guid.NewGuid();
        var notSent = Guid.NewGuid();
        using var cancel = new CancellationTokenSource();
        AiProviderConnection? connection = new("https://openrouter.ai/api/v1", "key-not-real", 1, 1, AiDataMode.Permissive);
        var harness = db.Harness(new OpenRouterProvider(new HttpClient(new SentThenCut(cancel)), () => connection));

        // The request reached the transport (the provider may hold it), then the caller gave up: no result, no usage, but the
        // ledger still knows which policy the request carried.
        var cut = await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), sent, Text, cancel.Token);
        Assert.Equal(AiFailureCode.Cancelled, cut.Failure?.Code);
        var row = Assert.Single(await db.RowsAsync(sent));
        Assert.Equal((AiProviderOutcome.Unknown, AiCostStatus.Unknown, "Cancelled", "permissive"),
            (row.ProviderOutcome, row.CostStatus, row.ErrorCode, row.DataPolicy));

        // Not configured: refused before any request is built, so no policy was applied to anything.
        connection = null;
        Assert.Equal(AiFailureCode.Unavailable, (await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), notSent, Text,
            default)).Failure?.Code);
        Assert.Null(Assert.Single(await db.RowsAsync(notSent)).DataPolicy);
    }

    [PostgresFact]
    public async Task Stale_pending_rows_become_unknown_after_fifteen_minutes()
    {
        var operation = Guid.NewGuid();
        var recorder = db.Recorder();
        var handle = await recorder.BeginAsync(new AiUsageOperation(AiOperationKind.Probe, operation), AiSpecialist.ReceiptExtractor,
            PinFor(AiProviderKind.OpenRouter), AiContracts.Receipt.Version);
        Assert.NotNull(handle);
        await using (var scope = db.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await context.Set<AiUsageCall>().Where(row => row.OperationId == operation)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.StartedAt, DateTimeOffset.UtcNow.AddMinutes(-16)));
        }
        Assert.True(await recorder.MarkStalePendingAsync(default) >= 1);
        var row = Assert.Single(await db.RowsAsync(operation));
        Assert.Equal((AiCostStatus.Unknown, AiProviderOutcome.Unknown, "Interrupted"), (row.CostStatus, row.ProviderOutcome, row.ErrorCode));
        Assert.Null(row.CostUsd);
    }

    [PostgresFact]
    public async Task Local_budget_blocks_openrouter_without_dispatch_but_never_sparky()
    {
        var recorderAdmin = db.Services;
        await using (var scope = recorderAdmin.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            context.Add(new AiUsageCall
            {
                Id = Guid.NewGuid(), OperationKind = AiOperationKind.Direct, OperationId = Guid.NewGuid(), ContractVersion = "v",
                Specialist = AiSpecialist.ReceiptExtractor, Provider = AiProviderKind.OpenRouter, RequestedModel = "vendor/requested",
                CostUsd = 0.02m, CostStatus = AiCostStatus.Reported, ProviderOutcome = AiProviderOutcome.Succeeded,
                StartedAt = DateTimeOffset.UtcNow.AddSeconds(-5), MeteredAt = DateTimeOffset.UtcNow
            });
            await context.SaveChangesAsync();
            Assert.True(await AiUsageBudgetStore.SaveAsync(context, 0.01m, 80, true, 0, DateTimeOffset.UtcNow, default));
        }
        try
        {
            var provider = new Scripted((_, _) => Task.FromResult(new AiProviderResult(Receipt, null, 1, 1)));
            var harness = db.Harness(provider);
            var cloud = Guid.NewGuid();
            var blocked = await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.OpenRouter), cloud, Text, default);
            Assert.Equal(AiFailureCode.BudgetExceeded, blocked.Failure?.Code);
            Assert.Equal(0, provider.Calls);
            var audit = Assert.Single(await db.RowsAsync(cloud));
            Assert.Equal((AiProviderOutcome.NotDispatched, "BudgetExceeded"), (audit.ProviderOutcome, audit.ErrorCode));
            Assert.Null(audit.CostUsd);

            var local = Guid.NewGuid();
            var allowed = await harness.RunAsync(AiContracts.Receipt, PinFor(AiProviderKind.Sparky), local, Text, default);
            Assert.Null(allowed.Failure);
            Assert.Equal(1, provider.Calls);
        }
        finally
        {
            await using var scope = recorderAdmin.CreateAsyncScope();
            await AiUsageBudgetStore.SaveAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), 0.01m, 80, false, 1,
                DateTimeOffset.UtcNow, default);
        }
    }

    /// <summary>Transport that receives the request, then the caller cancels while it is still held.</summary>
    private sealed class SentThenCut(CancellationTokenSource caller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await caller.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The request is never answered.");
        }
    }

    private sealed class Scripted(Func<AiRequest, CancellationToken, Task<AiProviderResult>> script) : IAiProvider
    {
        private int calls;
        public int Calls => calls;

        public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return script(request, cancellationToken);
        }
    }
}

public sealed class UsageDatabase : IAsyncLifetime
{
    private readonly string? connection = IsolatedConnection(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable));
    private ServiceProvider? services;

    public IServiceProvider Services => services!;

    private static string? IsolatedConnection(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_u{Guid.NewGuid():N}";
        return builder.ConnectionString;
    }

    private static DbContextOptions<BasketDbContext> Options(string value)
        => new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(value, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options;

    public async Task InitializeAsync()
    {
        if (connection is null) return;
        await using (var migrations = new BasketDbContext(Options(connection))) await migrations.Database.MigrateAsync();
        services = Build(connection);
    }

    private static ServiceProvider Build(string value) => new ServiceCollection()
        .AddSingleton(Options(value)).AddScoped<BasketDbContext>(provider => new BasketDbContext(provider.GetRequiredService<DbContextOptions<BasketDbContext>>()))
        .BuildServiceProvider();

    public AiUsageRecorder Recorder() => new(Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
        NullLogger<AiUsageRecorder>.Instance);

    public AiHarness Harness(IAiProvider provider)
        => new(provider, NullLogger<AiHarness>.Instance, usage: Recorder());

    /// <summary>A recorder whose database cannot be reached.</summary>
    public static AiHarness BrokenHarness(IAiProvider provider)
    {
        var unreachable = Build("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=1;Pooling=false");
        return new AiHarness(provider, NullLogger<AiHarness>.Instance,
            usage: new AiUsageRecorder(unreachable.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                NullLogger<AiUsageRecorder>.Instance));
    }

    public async Task<AiUsageCall[]> RowsAsync(Guid operation)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Set<AiUsageCall>().AsNoTracking()
            .Where(row => row.OperationId == operation).OrderBy(row => row.StartedAt).ToArrayAsync();
    }

    public async Task DisposeAsync()
    {
        if (services is not null) await services.DisposeAsync();
        if (connection is null) return;
        Npgsql.NpgsqlConnection.ClearAllPools();
        await using var cleanup = new BasketDbContext(Options(connection));
        await cleanup.Database.EnsureDeletedAsync();
    }
}

/// <summary>Reporting API (OR06) over rows seeded in far-apart years so tests never see each other's data.</summary>
[Collection(nameof(IdentityDatabase))]
public sealed class AiUsageReportingTests(IdentityDatabase factory)
{
    private static AiUsageCall Row(DateTimeOffset at, AiProviderKind provider = AiProviderKind.OpenRouter, decimal? cost = null,
        AiCostStatus? status = null, string requested = "vendor/requested", string? actual = null, int? latency = null,
        AiSpecialist specialist = AiSpecialist.ReceiptExtractor, AiOperationKind kind = AiOperationKind.ReceiptJob, Guid? operation = null,
        AiProviderOutcome outcome = AiProviderOutcome.Succeeded, string? validation = "Validated") => new()
    {
        Id = Guid.NewGuid(), OperationKind = kind, OperationId = operation ?? Guid.NewGuid(), ContractVersion = "v", Specialist = specialist,
        Provider = provider, RequestedModel = requested, ActualModel = actual, CostUsd = cost,
        CostStatus = status ?? (cost is null ? AiCostStatus.Unknown : AiCostStatus.Reported), ProviderOutcome = outcome,
        ValidationOutcome = validation, StartedAt = at, CompletedAt = at, MeteredAt = at, LatencyMs = latency,
        InputTokens = 10, OutputTokens = 5
    };

    private async Task SeedAsync(params AiUsageCall[] rows)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private async Task<HttpClient> AdminAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var account = IdentityDatabase.TestAccount.Create(withWorkspace: false);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>();
        Assert.True((await users.CreateAsync(new BasketUser
        {
            Id = account.Id, UserName = account.Email, Email = account.Email, EmailConfirmed = true
        }, account.Password)).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        db.AccountGrants.Add(new AccountGrant { UserId = account.Id, Capability = AccountCapability.AiConfigurationAdmin });
        await db.SaveChangesAsync();
        var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, account);
        return client;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0)
        => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Usage_endpoints_require_the_ai_admin_grant()
    {
        using var ordinary = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(ordinary, factory.AccountA);
        foreach (var path in new[] { "summary", "by-model", "by-specialist", "timeseries", "calls", "budget" })
        {
            using var denied = await ordinary.GetAsync($"/api/v1/admin/ai/usage/{path}");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using var anonymous = factory.CreateBrowser();
        using var unauthenticated = await anonymous.GetAsync("/api/v1/admin/ai/usage/summary");
        Assert.True(unauthenticated.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }

    [PostgresFact]
    public async Task Many_micro_costs_sum_exactly_and_fake_is_excluded_by_default()
    {
        var day = Utc(2030, 3, 10, 12);
        var rows = Enumerable.Range(0, 1000).Select(_ => Row(day, cost: 0.000001234m)).ToList();
        rows.AddRange(Enumerable.Range(0, 3).Select(_ => Row(day, AiProviderKind.Fake, status: AiCostStatus.NotApplicable)));
        rows.Add(Row(day, status: AiCostStatus.Unknown));
        rows.Add(Row(day, AiProviderKind.Sparky, status: AiCostStatus.NotApplicable));
        rows.Add(Row(day, AiProviderKind.OpenRouter, outcome: AiProviderOutcome.NotDispatched, validation: null, status: AiCostStatus.NotApplicable));
        await SeedAsync(rows.ToArray());
        using var admin = await AdminAsync();

        var summary = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2030-03-10&to=2030-03-11");
        Assert.Equal(0.001234m, summary.GetProperty("knownCostUsd").GetDecimal());
        Assert.Equal(1002, summary.GetProperty("calls").GetInt32());
        Assert.Equal(1002, summary.GetProperty("succeededCalls").GetInt32());
        Assert.Equal(0, summary.GetProperty("failedCalls").GetInt32());
        Assert.Equal(1, summary.GetProperty("unknownCostCalls").GetInt32());
        Assert.Equal(1, summary.GetProperty("notDispatchedCalls").GetInt32());
        Assert.False(summary.GetProperty("includesFake").GetBoolean());

        var withFake = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2030-03-10&to=2030-03-11&includeFake=true");
        Assert.Equal(1005, withFake.GetProperty("calls").GetInt32());
        var onlyUnknown = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2030-03-10&to=2030-03-11&costStatus=Unknown");
        Assert.Equal(1, onlyUnknown.GetProperty("calls").GetInt32());
    }

    [PostgresFact]
    public async Task Latency_percentiles_use_nearest_rank()
    {
        var day = Utc(2033, 6, 1, 8);
        await SeedAsync(Enumerable.Range(1, 10).Select(i => Row(day.AddMinutes(i), cost: 0.1m, latency: i * 10)).ToArray());
        using var admin = await AdminAsync();
        var summary = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2033-06-01&to=2033-06-02");
        Assert.Equal((55d, 50, 100), (summary.GetProperty("avgLatencyMs").GetDouble(), summary.GetProperty("p50LatencyMs").GetInt32(),
            summary.GetProperty("p95LatencyMs").GetInt32()));
        Assert.Equal(10, summary.GetProperty("receiptJobs").GetInt32());
        Assert.Equal(0.1m, summary.GetProperty("avgKnownCostPerReceiptJobUsd").GetDecimal());
    }

    [PostgresFact]
    public async Task Day_buckets_follow_the_requested_timezone_across_the_dst_change()
    {
        // 2031-03-30 is the Europe/Rome spring-forward day (23 hours long).
        await SeedAsync(
            Row(Utc(2031, 3, 29, 22, 30), cost: 1m), Row(Utc(2031, 3, 29, 23, 30), cost: 1m),
            Row(Utc(2031, 3, 30, 21, 59), cost: 1m), Row(Utc(2031, 3, 30, 22, 0), cost: 1m));
        using var admin = await AdminAsync();

        var rome = await GetAsync(admin, "/api/v1/admin/ai/usage/timeseries?granularity=day&from=2031-03-29&to=2031-04-01&tz=Europe/Rome");
        Assert.Equal(new[] { ("2031-03-29", 1), ("2031-03-30", 2), ("2031-03-31", 1) },
            rome.EnumerateArray().Select(item => (item.GetProperty("day").GetString()!, item.GetProperty("calls").GetInt32())).ToArray());
        var utc = await GetAsync(admin, "/api/v1/admin/ai/usage/timeseries?granularity=day&from=2031-03-29&to=2031-04-01");
        Assert.Equal(new[] { 2, 2, 0 }, utc.EnumerateArray().Select(item => item.GetProperty("calls").GetInt32()).ToArray());
        // Date-only bounds are local midnights: [2031-03-30, 2031-03-31) in Rome is the 23-hour day.
        var oneDay = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2031-03-30&to=2031-03-31&tz=Europe/Rome");
        Assert.Equal(2, oneDay.GetProperty("calls").GetInt32());
        Assert.Equal(2m, oneDay.GetProperty("knownCostUsd").GetDecimal());
    }

    [PostgresFact]
    public async Task By_model_groups_historical_models_that_are_in_no_catalog_and_falls_back_to_the_requested_id()
    {
        var day = Utc(2032, 5, 5, 10);
        await SeedAsync(
            Row(day, cost: 0.25m, requested: "vendor/alias", actual: "retired/model-x"),
            Row(day.AddMinutes(1), cost: 0.75m, requested: "vendor/alias", actual: "retired/model-x"),
            Row(day.AddMinutes(2), cost: 0.1m, requested: "vendor/only-requested"),
            Row(day.AddMinutes(3), status: AiCostStatus.Unknown, requested: "vendor/alias", actual: "retired/model-x"),
            Row(day.AddMinutes(4), AiProviderKind.Sparky, status: AiCostStatus.NotApplicable, requested: "local-model"));
        using var admin = await AdminAsync();

        var models = await GetAsync(admin, "/api/v1/admin/ai/usage/by-model?from=2032-05-05&to=2032-05-06");
        var byName = models.EnumerateArray().ToDictionary(item => item.GetProperty("provider").GetString() + "/" + item.GetProperty("model").GetString());
        var retired = byName["OpenRouter/retired/model-x"];
        Assert.Equal(("vendor/alias", 3, 1.0m, 1), (retired.GetProperty("requestedModel").GetString(), retired.GetProperty("calls").GetInt32(),
            retired.GetProperty("knownCostUsd").GetDecimal(), retired.GetProperty("unknownCostCalls").GetInt32()));
        Assert.Equal(0.5m, retired.GetProperty("avgKnownCostUsd").GetDecimal());
        Assert.Equal(0.1m, byName["OpenRouter/vendor/only-requested"].GetProperty("knownCostUsd").GetDecimal());
        Assert.Equal(JsonValueKind.Null, byName["Sparky/local-model"].GetProperty("avgKnownCostUsd").ValueKind);

        var filtered = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2032-05-05&to=2032-05-06&model=vendor/alias");
        Assert.Equal(3, filtered.GetProperty("calls").GetInt32());
        var specialists = await GetAsync(admin, "/api/v1/admin/ai/usage/by-specialist?from=2032-05-05&to=2032-05-06&provider=OpenRouter");
        Assert.Equal(4, Assert.Single(specialists.EnumerateArray()).GetProperty("calls").GetInt32());
    }

    [PostgresFact]
    public async Task Calls_are_keyset_paginated_and_sanitized_and_inputs_are_bounded()
    {
        var at = Utc(2034, 1, 1, 9);
        await SeedAsync(Enumerable.Range(0, 5).Select(i => Row(i < 2 ? at : at.AddMinutes(i), cost: 0.01m)).ToArray());
        using var admin = await AdminAsync();
        var seen = new List<string>();
        string? cursor = null;
        for (var page = 0; page < 5; page++)
        {
            var result = await GetAsync(admin, "/api/v1/admin/ai/usage/calls?from=2034-01-01&to=2034-01-02&limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
            seen.AddRange(result.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!));
            Assert.All(result.GetProperty("items").EnumerateArray(), item => Assert.False(item.TryGetProperty("workspaceId", out _)));
            cursor = result.GetProperty("nextCursor").GetString();
            if (cursor is null) break;
        }
        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());

        foreach (var bad in new[] { "calls?limit=201", "calls?cursor=%21%21", "summary?from=2034-01-01&to=2035-06-01", "summary?from=2034-01-02&to=2034-01-01",
                     "summary?tz=Mars/Base", "summary?provider=Nope", "summary?outcome=maybe", "timeseries?granularity=hour" })
        {
            using var response = await admin.GetAsync("/api/v1/admin/ai/usage/" + bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [PostgresFact]
    public async Task Calls_expose_the_data_policy_each_openrouter_call_was_sent_with()
    {
        var at = Utc(2037, 2, 2, 9);
        var permissive = Row(at, cost: 0.01m);
        permissive.DataPolicy = "permissive";
        var protectedCall = Row(at.AddMinutes(1), cost: 0.01m);
        protectedCall.DataPolicy = "protected";
        var local = Row(at.AddMinutes(2), AiProviderKind.Sparky, status: AiCostStatus.NotApplicable);
        await SeedAsync(permissive, protectedCall, local);
        using var admin = await AdminAsync();

        var calls = await GetAsync(admin, "/api/v1/admin/ai/usage/calls?from=2037-02-02&to=2037-02-03");
        var policies = calls.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("dataPolicy"));
        Assert.Equal(3, policies.Count);
        Assert.Equal("permissive", policies[permissive.Id].GetString());
        Assert.Equal("protected", policies[protectedCall.Id].GetString());
        Assert.Equal(JsonValueKind.Null, policies[local.Id].ValueKind);
    }

    [PostgresFact]
    public async Task Budget_is_versioned_and_reported_in_the_summary()
    {
        using var admin = await AdminAsync();
        var initial = await GetAsync(admin, "/api/v1/admin/ai/usage/budget");
        Assert.False(initial.GetProperty("enabled").GetBoolean());
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);

        async Task<HttpResponseMessage> Put(string version, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/ai/usage/budget") { Content = JsonContent.Create(body) };
            if (version.Length > 0) request.Headers.IfMatch.Add(new EntityTagHeaderValue(version));
            request.Headers.Add("X-CSRF-TOKEN", csrf);
            return await admin.SendAsync(request);
        }

        using var missing = await Put("", new { limitUsd = 5m, enabled = true });
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        var current = initial.GetProperty("version").GetInt64();
        using var saved = await Put($"\"{current}\"", new { limitUsd = 5m, warnPercent = 70, enabled = true });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal($"\"{current + 1}\"", saved.Headers.ETag?.Tag);
        using var stale = await Put($"\"{current}\"", new { limitUsd = 6m, enabled = true });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var invalid = await Put($"\"{current + 1}\"", new { limitUsd = -1m, enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var summary = await GetAsync(admin, "/api/v1/admin/ai/usage/summary?from=2036-01-01&to=2036-01-02");
        var budget = summary.GetProperty("budget");
        Assert.Equal((5m, 70, true), (budget.GetProperty("limitUsd").GetDecimal(), budget.GetProperty("warnPercent").GetInt32(),
            budget.GetProperty("enabled").GetBoolean()));

        using var disabled = await Put($"\"{current + 1}\"", new { limitUsd = 5m, warnPercent = 70, enabled = false });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
    }
}
