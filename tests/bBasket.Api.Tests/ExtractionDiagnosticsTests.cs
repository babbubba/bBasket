using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Quartz;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// ADR-36 structured extraction diagnostics (EV05). Unit tests run without a database: disabled by default, capture through the
/// harness observer with a fake provider, retention clamp and purge selection. The database and HTTP tests at the end need
/// BBASKET_TEST_POSTGRES (Docker): written and compiled, not executed when it is missing.
/// </summary>
public sealed class ExtractionDiagnosticsUnitTests
{
    private const string PrivateText = "SYNTHETIC PRIVATE PRINTED TEXT";
    private static readonly ExtractionDiagnosticScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 0, 0);

    [Fact]
    public void Diagnostics_are_disabled_by_default_and_never_enabled_by_a_missing_or_invalid_value()
    {
        Assert.False(ExtractionDiagnosticsOptions.From(null).Enabled);
        Assert.False(ExtractionDiagnosticsOptions.From(Config([])).Enabled);
        Assert.False(ExtractionDiagnosticsOptions.From(Config(new() { ["Diagnostics:ReceiptExtraction:Enabled"] = "yes please" })).Enabled);
        Assert.True(ExtractionDiagnosticsOptions.From(Config(new() { ["Diagnostics:ReceiptExtraction:Enabled"] = "true" })).Enabled);

        var provider = new ServiceCollection().AddExtractionDiagnostics(Config([])).BuildServiceProvider();
        Assert.Same(DisabledExtractionDiagnostics.Instance, provider.GetRequiredService<IExtractionDiagnostics>());
        Assert.False(provider.GetRequiredService<IExtractionDiagnostics>().Enabled);
    }

    [Fact]
    public void Enabled_configuration_registers_the_storage_sink()
    {
        var services = new ServiceCollection().AddLogging().AddExtractionDiagnostics(
            Config(new() { ["Diagnostics:ReceiptExtraction:Enabled"] = "true" }));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<StorageExtractionDiagnostics>(provider.GetRequiredService<IExtractionDiagnostics>());
    }

    [Theory]
    [InlineData(null, 72)]
    [InlineData("0", 72)]
    [InlineData("-5", 72)]
    [InlineData("abc", 72)]
    [InlineData("1", 1)]
    [InlineData("24", 24)]
    [InlineData("336", 336)]
    [InlineData("337", 336)]
    [InlineData("100000", 336)]
    public void Retention_defaults_to_72_hours_and_is_clamped_to_336(string? configured, int expected)
    {
        var values = new Dictionary<string, string?>();
        if (configured is not null) values["Diagnostics:ReceiptExtraction:RetentionHours"] = configured;
        var options = ExtractionDiagnosticsOptions.From(Config(values));
        Assert.Equal(expected, options.RetentionHours);
        Assert.Equal(TimeSpan.FromHours(expected), options.Retention);
    }

    [Fact]
    public void Job_budget_is_clamped_and_an_artifact_never_exceeds_a_quarter_of_it()
    {
        Assert.Equal(4L * 1024 * 1024, ExtractionDiagnosticsOptions.Normalize(true, 0, 0).MaxBytesPerJob);
        Assert.Equal(ExtractionDiagnosticsOptions.MinMaxBytesPerJob, ExtractionDiagnosticsOptions.Normalize(true, 0, 10).MaxBytesPerJob);
        Assert.Equal(ExtractionDiagnosticsOptions.MaxMaxBytesPerJob, ExtractionDiagnosticsOptions.Normalize(true, 0, long.MaxValue).MaxBytesPerJob);
        Assert.Equal(1024 * 1024, ExtractionDiagnosticsOptions.Normalize(true, 0, 0).MaxBytesPerArtifact);
    }

    [Fact]
    public async Task Disabled_sink_writes_nothing_and_never_touches_storage_or_database()
    {
        var scopes = new ThrowingScopeFactory();
        var sink = new StorageExtractionDiagnostics(scopes, ExtractionDiagnosticsOptions.Disabled, TimeProvider.System,
            NullLogger<StorageExtractionDiagnostics>.Instance);
        Assert.False(sink.Enabled);
        await sink.CaptureAsync(Scope, ExtractionDiagnosticStages.Evidence, new { text = PrivateText }, default);
        Assert.Equal(0, scopes.Requests);

        await DisabledExtractionDiagnostics.Instance.CaptureAsync(Scope, ExtractionDiagnosticStages.Evidence, new { text = PrivateText }, default);
    }

    [Fact]
    public async Task A_failing_enabled_sink_never_throws_and_logs_no_content()
    {
        var scopes = new ThrowingScopeFactory();
        var log = new RecordingLogger<StorageExtractionDiagnostics>();
        var sink = new StorageExtractionDiagnostics(scopes, ExtractionDiagnosticsOptions.Normalize(true, 72, 0), TimeProvider.System, log);
        await sink.CaptureAsync(Scope, ExtractionDiagnosticStages.TranscriberRaw, new { text = PrivateText }, default);
        Assert.Equal(1, scopes.Requests);
        var message = Assert.Single(log.Messages);
        Assert.DoesNotContain(PrivateText, message, StringComparison.Ordinal);
        Assert.Contains(Scope.JobId.ToString(), message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oversized_artifacts_are_skipped_before_any_storage_access()
    {
        var scopes = new ThrowingScopeFactory();
        var sink = new StorageExtractionDiagnostics(scopes, ExtractionDiagnosticsOptions.Normalize(true, 72, 64 * 1024), TimeProvider.System,
            NullLogger<StorageExtractionDiagnostics>.Instance);
        await sink.CaptureAsync(Scope, ExtractionDiagnosticStages.TranscriberRaw, new { text = new string('x', 40_000) }, default);
        Assert.Equal(0, scopes.Requests);
    }

    [Fact]
    public async Task The_harness_observer_receives_the_raw_exchange_and_cannot_change_the_result()
    {
        var provider = new Replay("image_index=0 text [100, 200, 600, 300]\n" + PrivateText);
        var harness = new AiHarness(provider, NullLogger<AiHarness>.Instance);
        var pin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky, "synthetic", "synthetic-model", false,
            AiContracts.ReceiptLayout.Version);
        var input = new AiInput("", [new AiImage(new byte[] { 7, 3, 2 }, "image/png")]);

        var baseline = await harness.RunAsync(AiContracts.ReceiptLayout, pin, Guid.NewGuid(), input, default);
        AiRawExchange? seen = null;
        var observed = await harness.RunAsync(AiContracts.ReceiptLayout, pin, Guid.NewGuid(), input, default, exchange =>
        {
            seen = exchange;
            return Task.CompletedTask;
        });
        Assert.Equal(PrivateText, Assert.Single(observed.Value!.Lines).Text);
        Assert.Equal(Assert.Single(baseline.Value!.Lines).Text, Assert.Single(observed.Value.Lines).Text);
        Assert.NotNull(seen);
        Assert.Equal(AiContracts.ReceiptLayout.Version, seen.ContractVersion);
        Assert.Equal(AiSpecialist.ReceiptTranscriber, seen.Specialist);
        Assert.Contains(PrivateText, seen.RawText, StringComparison.Ordinal);
        Assert.Equal(AiContracts.ReceiptLayout.Instructions, seen.Instructions);
        Assert.Null(seen.SchemaJson);

        // A throwing observer is logged by type only and the result is unchanged.
        var log = new RecordingLogger<AiHarness>();
        var guarded = await new AiHarness(provider, log).RunAsync(AiContracts.ReceiptLayout, pin, Guid.NewGuid(), input, default,
            _ => throw new InvalidOperationException(PrivateText));
        Assert.Equal(PrivateText, Assert.Single(guarded.Value!.Lines).Text);
        Assert.DoesNotContain(log.Messages, message => message.Contains(PrivateText, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enabled_capture_through_the_harness_observer_records_each_stage_with_hashes_not_image_bytes()
    {
        var recorder = new RecordingSink(enabled: true);
        var capture = new SegmentDiagnosticsCapture(recorder, Scope);
        var image = new AiImage(Encoding.ASCII.GetBytes("synthetic image bytes"), "image/jpeg");
        var pin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky, "synthetic", "synthetic-model", false,
            AiContracts.ReceiptLayout.Version);
        var harness = new AiHarness(new Replay("image_index=0 text [100, 200, 600, 300]\n" + PrivateText), NullLogger<AiHarness>.Instance);
        var result = await harness.RunAsync(AiContracts.ReceiptLayout, pin, Guid.NewGuid(), new AiInput("", [image]), default,
            capture.Exchange(image));
        var layout = result.Value!;
        capture.ObserveTile(0, layout, layout);
        capture.Add(null, ExtractionDiagnosticStages.LayoutMerged, layout);
        capture.AddAssembled(new AiReceiptExtraction(new AiReceiptMerchant(null, null, null, null, null, []),
            new AiReceiptDocument(null, null, null, null, null, null, null, []), new AiReceiptCoverage([0], false), [], [], [], [], []));
        await capture.FlushAsync(default);

        var stages = recorder.Captures.Select(item => item.Stage).ToArray();
        foreach (var expected in new[]
                 {
                     ExtractionDiagnosticStages.TileImage, ExtractionDiagnosticStages.Pin, ExtractionDiagnosticStages.TranscriberRaw,
                     ExtractionDiagnosticStages.LayoutParsed, ExtractionDiagnosticStages.LayoutRefined, ExtractionDiagnosticStages.LayoutMerged,
                     ExtractionDiagnosticStages.Assembled, ExtractionDiagnosticStages.SpatialOutcomes, ExtractionDiagnosticStages.Ledger,
                     ExtractionDiagnosticStages.Anomalies
                 })
            Assert.Contains(expected, stages);
        Assert.All(recorder.Captures, item => Assert.Equal(Scope.JobId, item.Scope.JobId));
        Assert.Equal(0, recorder.Captures.Single(item => item.Stage == ExtractionDiagnosticStages.TileImage).Scope.TileIndex);

        var tileJson = JsonSerializer.Serialize(recorder.Captures.Single(item => item.Stage == ExtractionDiagnosticStages.TileImage).Content);
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(image.Bytes.Span)), tileJson, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic image bytes", tileJson, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(image.Bytes.ToArray()), tileJson, StringComparison.Ordinal);
        var raw = JsonSerializer.Serialize(recorder.Captures.Single(item => item.Stage == ExtractionDiagnosticStages.TranscriberRaw).Content);
        Assert.Contains(PrivateText, raw, StringComparison.Ordinal);
        // The key of the provider never exists in the exchange: only contract, pin and text are recorded.
        var pinned = JsonSerializer.Serialize(recorder.Captures.Single(item => item.Stage == ExtractionDiagnosticStages.Pin).Content);
        Assert.DoesNotContain("apiKey", pinned, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_faulty_sink_cannot_fail_the_flush()
    {
        var capture = new SegmentDiagnosticsCapture(new RecordingSink(enabled: true, fail: true), Scope);
        capture.Add(null, ExtractionDiagnosticStages.Evidence, new { });
        await capture.FlushAsync(default);
    }

    [Fact]
    public void Purge_selects_exactly_the_rows_whose_retention_elapsed()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        ExtractionDiagnosticArtifact Row(TimeSpan expiresIn) => new() { Id = Guid.NewGuid(), ExpiresAt = now + expiresIn };
        var expired = Row(TimeSpan.FromMinutes(-1));
        var boundary = Row(TimeSpan.Zero);
        var live = Row(TimeSpan.FromHours(1));
        var selected = new[] { expired, boundary, live }.AsQueryable().Where(ExtractionDiagnosticArtifact.Expired(now)).ToArray();
        Assert.Equal(new[] { expired.Id, boundary.Id }.Order().ToArray(), selected.Select(row => row.Id).Order().ToArray());
        Assert.DoesNotContain(live, selected);
    }

    [Fact]
    public async Task The_purge_job_is_added_next_to_the_processing_jobs_without_replacing_them()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Services.AddQuartz(quartz => quartz.AddJob<Placeholder>(job => job.WithIdentity("placeholder").StoreDurably()));
        builder.Services.AddExtractionDiagnosticsPurgeJob();
        builder.Services.AddQuartzHostedService();
        using var host = builder.Build();
        await host.StartAsync();
        try
        {
            var scheduler = await host.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
            Assert.NotNull(await scheduler.GetJobDetail(new JobKey("placeholder")));
            Assert.NotNull(await scheduler.GetJobDetail(ExtractionDiagnosticsPurgeQuartzJob.Key));
            Assert.Single(await scheduler.GetTriggersOfJob(ExtractionDiagnosticsPurgeQuartzJob.Key));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private sealed class Placeholder : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Replay(string body) : IAiProvider
    {
        public Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken)
            => Task.FromResult(new AiProviderResult(body, null));
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public int Requests { get; private set; }
        public IServiceScope CreateScope()
        {
            Requests++;
            throw new IOException(PrivateText);
        }
    }

    private sealed class RecordingSink(bool enabled, bool fail = false) : IExtractionDiagnostics
    {
        public List<(ExtractionDiagnosticScope Scope, string Stage, object Content)> Captures { get; } = [];
        public bool Enabled => enabled;
        public ValueTask CaptureAsync(ExtractionDiagnosticScope scope, string stage, object content, CancellationToken ct)
        {
            if (fail) throw new InvalidOperationException(PrivateText);
            Captures.Add((scope, stage, content));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}

/// <summary>
/// Database and HTTP tests of the diagnostics endpoints, the purge job and the storage sweep. NOT EXECUTED when Docker is down
/// (they need BBASKET_TEST_POSTGRES): they are compiled with the suite and skipped without it.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class ExtractionDiagnosticsDatabaseTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Diagnostics_are_not_found_while_disabled_even_for_an_admin_member()
    {
        var admin = await NewClientAsync(factory, workspace: true, AccountCapability.AiConfigurationAdmin);
        using var response = await admin.Http.GetAsync($"/api/v1/receipts/{Guid.NewGuid()}/jobs/{Guid.NewGuid()}/diagnostics");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [PostgresFact]
    public async Task Only_an_admin_member_of_the_owning_workspace_reads_diagnostics_and_every_read_is_audited()
    {
        using var enabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ExtractionDiagnosticsOptions>();
            services.AddSingleton(ExtractionDiagnosticsOptions.Normalize(true, 72, 0));
        }));
        var owner = await NewClientAsync(enabled, workspace: true, AccountCapability.AiConfigurationAdmin);
        var member = await NewClientAsync(enabled, workspace: true);
        var adminWithoutWorkspace = await NewClientAsync(enabled, workspace: false, AccountCapability.AiConfigurationAdmin);
        var otherAdmin = await NewClientAsync(enabled, workspace: true, AccountCapability.AiConfigurationAdmin);
        try
        {
            var (receiptId, jobId, artifactId) = await SeedAsync(enabled, owner, "{\"content\":{\"text\":\"synthetic\"}}", TimeSpan.FromHours(1));
            var list = $"/api/v1/receipts/{receiptId}/jobs/{jobId}/diagnostics";
            var item = list + "/" + artifactId;

            using var ok = await owner.Http.GetAsync(list);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var rows = await ok.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(artifactId, Assert.Single(rows.EnumerateArray()).GetProperty("id").GetGuid());
            using var content = await owner.Http.GetAsync(item);
            Assert.Equal(HttpStatusCode.OK, content.StatusCode);
            Assert.Equal("application/json", content.Content.Headers.ContentType?.MediaType);
            Assert.True(content.Headers.CacheControl is { NoStore: true, Private: true });
            Assert.Contains("synthetic", await content.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            // A plain member and an admin without a workspace fail the policy; another workspace's admin sees nothing.
            foreach (var url in new[] { list, item })
            {
                using var plain = await member.Http.GetAsync(url);
                Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
                using var noWorkspace = await adminWithoutWorkspace.Http.GetAsync(url);
                Assert.Equal(HttpStatusCode.Forbidden, noWorkspace.StatusCode);
                using var foreign = await otherAdmin.Http.GetAsync(url);
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            }

            // Both reads of the owner were audited, with the actor, and nothing was audited for the refused callers.
            await using var scope = enabled.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(owner.Account.WorkspaceId!.Value);
            var audit = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ExtractionDiagnosticAccesses.AsNoTracking()
                .Where(row => row.JobId == jobId).ToArrayAsync();
            Assert.Equal(["List", "Read"], audit.Select(row => row.Action).Order().ToArray());
            Assert.All(audit, row => Assert.Equal(owner.Account.Id, row.ActorId));
            Assert.Equal(artifactId, audit.Single(row => row.Action == "Read").ArtifactId);
        }
        finally
        {
            foreach (var client in new[] { owner, member, adminWithoutWorkspace, otherAdmin }) client.Http.Dispose();
        }
    }

    [PostgresFact]
    public async Task Expired_artifacts_answer_404_and_the_purge_deletes_object_and_row_while_the_sweep_keeps_live_ones()
    {
        using var enabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ExtractionDiagnosticsOptions>();
            services.AddSingleton(ExtractionDiagnosticsOptions.Normalize(true, 72, 0));
        }));
        var owner = await NewClientAsync(enabled, workspace: true, AccountCapability.AiConfigurationAdmin);
        try
        {
            var (receiptId, jobId, expiredId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromMinutes(-5), createdAgo: TimeSpan.FromHours(80));
            var (_, _, liveId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromHours(10), existingJob: (receiptId, jobId));
            var workspace = owner.Account.WorkspaceId!.Value;
            var directory = Path.Combine(factory.StorageRoot, workspace.ToString("N"));
            foreach (var file in Directory.EnumerateFiles(directory, "*.blob")) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-10));

            using var expired = await owner.Http.GetAsync($"/api/v1/receipts/{receiptId}/jobs/{jobId}/diagnostics/{expiredId}");
            Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);

            await using var scope = enabled.Services.CreateAsyncScope();
            var sweep = await scope.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
            Assert.True(sweep.RemovedObjects >= 0);
            // The sweep purges expired diagnostics itself (TTL without the Quartz job); a second purge finds nothing left.
            Assert.True(sweep.PurgedDiagnostics >= 1);
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ExtractionDiagnosticsPurger>().PurgeAsync(default));

            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var remaining = await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().Where(row => row.JobId == jobId)
                .Select(row => row.Id).ToArrayAsync();
            Assert.Equal([liveId], remaining);
            using var live = await owner.Http.GetAsync($"/api/v1/receipts/{receiptId}/jobs/{jobId}/diagnostics/{liveId}");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        }
        finally
        {
            owner.Http.Dispose();
        }
    }

    [PostgresFact]
    public async Task The_purge_counts_a_missing_object_as_deleted_and_never_stalls_behind_an_undeletable_one()
    {
        using var enabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ExtractionDiagnosticsOptions>();
            services.AddSingleton(ExtractionDiagnosticsOptions.Normalize(true, 72, 0));
        }));
        var owner = await NewClientAsync(enabled, workspace: true, AccountCapability.AiConfigurationAdmin);
        try
        {
            // Oldest first: the undeletable row heads the queue, then a row whose object is already gone, then a normal one.
            var (receiptId, jobId, stuckId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromHours(-3), createdAgo: TimeSpan.FromHours(80));
            var (_, _, goneId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromHours(-2), createdAgo: TimeSpan.FromHours(80), existingJob: (receiptId, jobId));
            var (_, _, normalId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromHours(-1), createdAgo: TimeSpan.FromHours(80), existingJob: (receiptId, jobId));

            await using var scope = enabled.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var keys = await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().Where(row => row.JobId == jobId)
                .ToDictionaryAsync(row => row.Id, row => row.ObjectKey);
            var storage = new FaultyStorage(scope.ServiceProvider.GetRequiredService<IObjectStorage>(), keys[stuckId], keys[goneId]);
            var purger = new ExtractionDiagnosticsPurger(db, storage, TimeProvider.System, NullLogger<ExtractionDiagnosticsPurger>.Instance);

            Assert.True(await purger.PurgeAsync(default) >= 2);
            var remaining = await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().AsNoTracking().Where(row => row.JobId == jobId)
                .Select(row => row.Id).ToArrayAsync();
            Assert.Equal([stuckId], remaining);
            Assert.DoesNotContain(normalId, remaining);
        }
        finally
        {
            owner.Http.Dispose();
        }
    }

    [PostgresFact]
    public async Task The_storage_sweep_also_purges_expired_diagnostics_so_the_ttl_holds_without_the_processing_scheduler()
    {
        using var enabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ExtractionDiagnosticsOptions>();
            services.AddSingleton(ExtractionDiagnosticsOptions.Normalize(true, 72, 0));
        }));
        var owner = await NewClientAsync(enabled, workspace: true, AccountCapability.AiConfigurationAdmin);
        try
        {
            var (_, jobId, expiredId) = await SeedAsync(enabled, owner, "{}", TimeSpan.FromMinutes(-5), createdAgo: TimeSpan.FromHours(80));
            await using var scope = enabled.Services.CreateAsyncScope();
            var sweep = await scope.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
            Assert.True(sweep.PurgedDiagnostics >= 1);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.DoesNotContain(expiredId, await db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.JobId == jobId).Select(row => row.Id).ToArrayAsync());
        }
        finally
        {
            owner.Http.Dispose();
        }
    }

    /// <summary>Real storage except for two keys: one cannot be deleted (IOException), one is already gone (DirectoryNotFound).</summary>
    private sealed class FaultyStorage(IObjectStorage inner, Guid stuck, Guid gone) : IObjectStorage
    {
        public Task<IPendingObject> StageAsync(Guid workspaceId, Stream content, long maxBytes, CancellationToken cancellationToken)
            => inner.StageAsync(workspaceId, content, maxBytes, cancellationToken);
        public Stream OpenRead(Guid workspaceId, Guid key) => inner.OpenRead(workspaceId, key);
        public IEnumerable<StoredObject> ListOrphanCandidates(DateTimeOffset cutoff) => inner.ListOrphanCandidates(cutoff);
        public void Delete(StoredObject candidate)
        {
            if (candidate.Key == stuck) throw new IOException("synthetic undeletable object");
            if (candidate.Key == gone) throw new DirectoryNotFoundException("synthetic missing folder");
            inner.Delete(candidate);
        }
    }

    private sealed record Session(HttpClient Http, string Token, IdentityDatabase.TestAccount Account);

    private async Task<Session> NewClientAsync(WebApplicationFactory<Program> host, bool workspace, AccountCapability? capability = null)
    {
        var account = IdentityDatabase.TestAccount.Create(workspace);
        await factory.SeedAsync(account, capability);
        var http = host.CreateClient(new() { BaseAddress = IdentityDatabase.Origin, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-BBasket-Test-Browser-Address", $"2001:db8::{Random.Shared.Next(1, 0xffff):x}");
        await IdentityHttpTests.LoginAsync(http, account);
        return new Session(http, await IdentityHttpTests.GetCsrfAsync(http), account);
    }

    /// <summary>Seeds an owner's receipt (through the API), a processing job and one stored artifact; returns their ids.</summary>
    private static async Task<(Guid ReceiptId, Guid JobId, Guid ArtifactId)> SeedAsync(WebApplicationFactory<Program> host, Session owner,
        string json, TimeSpan expiresIn, TimeSpan? createdAgo = null, (Guid ReceiptId, Guid JobId)? existingJob = null)
    {
        var workspace = owner.Account.WorkspaceId!.Value;
        Guid receiptId, draftId;
        if (existingJob is null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/receipts") { Content = JsonContent.Create(ManualReceipt()) };
            request.Headers.Add("X-CSRF-TOKEN", owner.Token);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var created = await owner.Http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadFromJsonAsync<JsonElement>();
            receiptId = body.GetProperty("receiptId").GetGuid();
            draftId = body.GetProperty("draftId").GetGuid();
        }
        else (receiptId, draftId) = (existingJob.Value.ReceiptId, Guid.Empty);

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var now = DateTimeOffset.UtcNow;
        var jobId = existingJob?.JobId ?? Guid.NewGuid();
        if (existingJob is null)
        {
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Id = jobId, WorkspaceId = workspace, ReceiptId = receiptId, DraftId = draftId, DraftVersion = 1,
                RequestedByUserId = owner.Account.Id, ConfigurationVersion = "synthetic", Status = ProcessingJobStatus.Succeeded,
                Checkpoint = ProcessingCheckpoint.Completed, CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync();
        }
        else draftId = await db.ProcessingJobs.Where(job => job.Id == jobId).Select(job => job.DraftId).SingleAsync();

        var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
        using var pending = await storage.StageAsync(workspace, new MemoryStream(Encoding.UTF8.GetBytes(json)), 1024 * 1024, default);
        pending.Promote();
        var created2 = now - (createdAgo ?? TimeSpan.Zero);
        var artifact = new ExtractionDiagnosticArtifact
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, JobId = jobId, DraftId = draftId, Attempt = 1,
            Stage = ExtractionDiagnosticStages.Evidence, ObjectKey = pending.Key, Sha256 = pending.Sha256, Bytes = pending.Bytes,
            CreatedAt = created2, ExpiresAt = now + expiresIn
        };
        db.ExtractionDiagnosticArtifacts.Add(artifact);
        await db.SaveChangesAsync();
        return (receiptId, jobId, artifact.Id);
    }

    private static object ManualReceipt() => new
    {
        header = new
        {
            merchantName = "Synthetic merchant", merchantAddress = "Synthetic street", purchaseDate = "2026-11-30", currency = "EUR",
            receiptNumber = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), declaredTotal = "2.50"
        },
        lines = new[] { new { description = "Fixture", kind = "Product", quantity = "1", unitPrice = "2.50", lineAmount = "2.50" } }
    };
}
