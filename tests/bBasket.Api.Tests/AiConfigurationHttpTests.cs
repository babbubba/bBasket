using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class AiConfigurationHttpTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Admin_selection_is_private_validated_versioned_and_does_not_change_queued_job_pins()
    {
        using var admin = factory.CreateBrowser();
        using var ordinary = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(admin, await CreateAdminAsync());
        await IdentityHttpTests.LoginAsync(ordinary, factory.AccountA);
        using var denied = await ordinary.GetAsync("/api/v1/admin/ai/models");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using var available = await admin.GetAsync("/api/v1/admin/ai/models");
        Assert.Equal(HttpStatusCode.OK, available.StatusCode);
        Assert.True(available.Headers.CacheControl?.NoStore);
        using var models = JsonDocument.Parse(await available.Content.ReadAsStringAsync());
        Assert.All(models.RootElement.EnumerateArray(), item =>
        {
            Assert.Equal("Fake", item.GetProperty("provider").GetString());
            Assert.False(item.TryGetProperty("serverModelId", out _));
        });

        using var initial = await admin.GetAsync("/api/v1/admin/ai/specialists");
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var etag = initial.Headers.ETag!.Tag;
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);
        using var missingCsrf = await SaveAsync(admin, "ProductResolver", "fake-text-v1", etag, token: null);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var incompatible = await SaveAsync(admin, "ReceiptTranscriber", "fake-text-v1", etag, csrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incompatible.StatusCode);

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
        var execution = await CreateRunningJobAsync(db, queue, actor, cancellationToken: default);

        using var saved = await SaveAsync(admin, "ProductResolver", "fake-text-v1", etag, csrf);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.NotEqual(etag, saved.Headers.ETag?.Tag);
        using var stale = await SaveAsync(admin, "ProductResolver", "fake-v1", etag, csrf);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var freshPin = await profiles.PinCurrentAsync(default);
        Assert.NotEqual(freshPin, execution.ConfigurationVersion);
        Assert.Equal("fake-text-v1", (await profiles.ResolvePinAsync(freshPin, AiSpecialist.ProductResolver, default))?.Model);
        Assert.Equal("fake-v1", (await profiles.ResolvePinAsync(execution.ConfigurationVersion, AiSpecialist.ProductResolver, default))?.Model);

        // The contract version is code, not stored choice: a revision saved before a contract bump keeps resolving.
        var revisionId = Guid.ParseExact(freshPin[3..], "N");
        var stored = await db.Set<AiConfigurationRevision>().SingleAsync(row => row.Id == revisionId);
        var storedProfiles = stored.ProfilesJson;
        Assert.Contains(AiContracts.Products.Version, storedProfiles, StringComparison.Ordinal);
        stored.ProfilesJson = storedProfiles.Replace(AiContracts.Products.Version, "product-resolve-v0", StringComparison.Ordinal);
        await db.SaveChangesAsync();
        try
        {
            var legacy = await profiles.ResolvePinAsync(freshPin, AiSpecialist.ProductResolver, default);
            Assert.Equal((AiContracts.Products.Version, "fake-text-v1"), (legacy?.Version, legacy?.Model));
        }
        finally
        {
            stored.ProfilesJson = storedProfiles;
            await db.SaveChangesAsync();
        }

        var harness = scope.ServiceProvider.GetRequiredService<AiHarness>();
        var input = new AiInput("synthetic", [new(new byte[] { 3 }, "image/png")]);
        var succeeded = await harness.RunForJobAsync(execution, AiContracts.ReceiptLayout, input, default);
        Assert.Single(succeeded.Value!.Lines);
        var rejected = await harness.RunForJobAsync(execution, AiContracts.ReceiptLayout, input, default);
        Assert.Equal(AiFailureCode.BudgetExceeded, rejected.Failure?.Code);
        var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == execution.JobId);
        Assert.Equal(1, job.CallsUsed);
        Assert.Equal(execution.ConfigurationVersion, job.ConfigurationVersion);
    }

    [PostgresFact]
    public async Task Provider_endpoints_report_state_without_secrets_and_the_probe_refuses_without_the_cloud_provider()
    {
        using var admin = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(admin, await CreateAdminAsync());
        var csrf = await IdentityHttpTests.GetCsrfAsync(admin);

        using var providers = await admin.GetAsync("/api/v1/admin/ai/providers");
        Assert.Equal(HttpStatusCode.OK, providers.StatusCode);
        var text = await providers.Content.ReadAsStringAsync();
        using var list = JsonDocument.Parse(text);
        var fake = list.RootElement.EnumerateArray().Single(row => row.GetProperty("kind").GetString() == "Fake");
        Assert.True(fake.GetProperty("available").GetBoolean());
        var cloud = list.RootElement.EnumerateArray().Single(row => row.GetProperty("kind").GetString() == "OpenRouter");
        Assert.False(cloud.GetProperty("enabled").GetBoolean());
        Assert.Equal("disabled", cloud.GetProperty("reason").GetString());
        Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);

        using var unavailable = await admin.GetAsync("/api/v1/admin/ai/models?provider=OpenRouter");
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        using var invalid = await admin.GetAsync("/api/v1/admin/ai/models?provider=Bogus");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var local = await admin.GetAsync("/api/v1/admin/ai/models?provider=Fake");
        using var models = JsonDocument.Parse(await local.Content.ReadAsStringAsync());
        Assert.Contains(models.RootElement.EnumerateArray(), row => row.GetProperty("compatibility").EnumerateArray()
            .Any(item => item.GetProperty("status").GetString() == "Verified"));

        using var probe = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/ai/models/probe") { Content = JsonContent.Create(new { }) };
        probe.Headers.Add("X-CSRF-TOKEN", csrf);
        using var invalidProbe = await admin.SendAsync(probe);
        Assert.Equal(HttpStatusCode.BadRequest, invalidProbe.StatusCode);
        using var cloudProbe = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/ai/models/probe")
            { Content = JsonContent.Create(new { specialist = "ProductResolver", provider = "OpenRouter", model = "acme/text-model" }) };
        cloudProbe.Headers.Add("X-CSRF-TOKEN", csrf);
        using var noCloud = await admin.SendAsync(cloudProbe);
        Assert.Equal(HttpStatusCode.Conflict, noCloud.StatusCode);
        using var localProbe = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/ai/models/probe")
            { Content = JsonContent.Create(new { specialist = "ProductResolver", provider = "Fake", model = "fake-text-v1" }) };
        localProbe.Headers.Add("X-CSRF-TOKEN", csrf);
        using var unsupported = await admin.SendAsync(localProbe);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unsupported.StatusCode);
        using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/admin/ai/models/refresh?provider=OpenRouter");
        refresh.Headers.Add("X-CSRF-TOKEN", csrf);
        using var refused = await admin.SendAsync(refresh);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var etag = (await admin.GetAsync("/api/v1/admin/ai/specialists")).Headers.ETag!.Tag;
        using var bad = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/ai/specialists/ProductResolver")
            { Content = JsonContent.Create(new { provider = "OpenRouter", model = "bad model!" }) };
        bad.Headers.IfMatch.Add(new EntityTagHeaderValue(etag));
        bad.Headers.Add("X-CSRF-TOKEN", csrf);
        using var rejected = await admin.SendAsync(bad);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }
    private static readonly (string, string?)[] CloudConfig = [("Ai:OpenRouter:Enabled", "true"), ("Ai:OpenRouter:ApiKey", "k-not-real")];

    private static AiConfigurationStore StoreFor(BasketDbContext db, (string, string?)[] config, OpenRouterCatalog? catalog,
        TimeProvider clock)
        => new(db, new AiProviderRouter(OpenRouterTests.Deployment(config), new FakeAiProvider(), null, catalog), clock);

    private static async Task RestoreFakeAsync(AiConfigurationStore fake, Guid actor, string? stamp)
    {
        // The shared test database must leave with the all-fake configuration the other tests expect.
        foreach (var specialist in Enum.GetValues<AiSpecialist>())
        {
            var version = (await fake.GetAsync(default)).Version;
            await fake.SaveAsync(specialist, null, "fake-v1", version, actor, stamp, default);
        }
    }

    [PostgresFact]
    public async Task Mixed_providers_share_one_snapshot_and_saving_one_specialist_preserves_the_others()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var clock = new OpenRouterTests.ManualClock();
        var handler = new OpenRouterTests.StubHandler(_ => OpenRouterTests.Json(HttpStatusCode.OK, OpenRouterTests.CatalogJson));
        var catalog = new OpenRouterCatalog(new HttpClient(handler), "k-not-real", clock);
        var store = StoreFor(db, CloudConfig, catalog, clock);
        var fakeOnly = StoreFor(db, [], null, clock);
        try
        {
            Assert.Equal([AiProviderKind.Fake, AiProviderKind.Sparky, AiProviderKind.OpenRouter],
                store.GetProviders().Select(row => row.Kind));
            Assert.Equal([true, false, true], store.GetProviders().Select(row => row.Available));
            var models = await store.DiscoverAsync(AiProviderKind.OpenRouter, default);
            Assert.Equal(4, models.Count);
            Assert.Empty(models.Single(row => row.Model == "acme/tiny").Specialists);
            Assert.Equal(AiCompatibilityStatus.Incompatible, models.Single(row => row.Model == "acme/text-model:free")
                .Compatibility.Single(row => row.Specialist == AiSpecialist.NutritionExtractor).Status);
            Assert.Equal(["fake-v1", "fake-text-v1"], (await store.DiscoverAsync(AiProviderKind.Fake, default)).Select(row => row.Model));
            Assert.Contains(await store.DiscoverAsync(null, default), row => row.Provider == AiProviderKind.OpenRouter);

            await RestoreFakeAsync(fakeOnly, account.Id, stamp);
            var before = await store.GetAsync(default);
            var saved = await store.SaveAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/text-model:free",
                before.Version, account.Id, stamp, default);
            Assert.Equal(before.Version + 1, saved.Version);
            Assert.Equal((AiProviderKind.OpenRouter, "acme/text-model:free"), (saved.Selections.Single(row => row.Specialist == AiSpecialist.ProductResolver).Provider!.Value,
                saved.Selections.Single(row => row.Specialist == AiSpecialist.ProductResolver).Model));
            Assert.Equal(before.Selections.Where(row => row.Specialist != AiSpecialist.ProductResolver),
                saved.Selections.Where(row => row.Specialist != AiSpecialist.ProductResolver));

            var withTranscriber = await store.SaveAsync(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "acme/vision-model",
                saved.Version, account.Id, stamp, default);
            Assert.Equal(2, withTranscriber.Selections.Count(row => row.Provider == AiProviderKind.OpenRouter));
            Assert.Equal(3, withTranscriber.Selections.Count(row => row.Provider == AiProviderKind.Fake));

            var snapshot = await store.PinCurrentAsync(default);
            Assert.StartsWith("ai-", snapshot, StringComparison.Ordinal);
            var transcriber = await store.ResolvePinAsync(snapshot, AiSpecialist.ReceiptTranscriber, default);
            Assert.Equal((AiProviderKind.OpenRouter, "acme/vision-model", "acme/vision-model", false, AiContracts.ReceiptLayoutJson.Version),
                (transcriber!.Provider, transcriber.Model, transcriber.ServerModelId, transcriber.StructuredOutput, transcriber.Version));
            // Without the cloud provider the same stored configuration is not usable and nothing falls back.
            Assert.Equal("ai-unconfigured-v1", await fakeOnly.PinCurrentAsync(default));

            async Task<string?> CodeAsync(AiSpecialist specialist, AiProviderKind? provider, string model)
                => (await Assert.ThrowsAsync<AiConfigurationException>(() => store.SaveAsync(specialist, provider, model,
                    withTranscriber.Version, account.Id, stamp, default))).Code;
            Assert.Equal("model_incompatible", await CodeAsync(AiSpecialist.NutritionExtractor, AiProviderKind.OpenRouter, "acme/text-model:free"));
            Assert.Equal("model_incompatible", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/tiny"));
            Assert.Equal("model_incompatible", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "openrouter/auto"));
            Assert.Equal("model_unavailable", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/not-listed"));
            Assert.Equal("provider_unavailable", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.Sparky, "local"));
            Assert.Equal("configuration_version_mismatch", (await Assert.ThrowsAsync<AiConfigurationException>(() => store.SaveAsync(
                AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/vision-model", before.Version, account.Id, stamp, default))).Code);
            Assert.Equal("forbidden", (await Assert.ThrowsAsync<AiConfigurationException>(() => store.SaveAsync(
                AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/vision-model", withTranscriber.Version, account.Id,
                "wrong-stamp", default))).Code);

            // A stale catalog keeps the active configuration and refuses new selections.
            clock.Advance(OpenRouterCatalog.Ttl + TimeSpan.FromSeconds(1));
            handler.Respond = _ => OpenRouterTests.Json(HttpStatusCode.ServiceUnavailable, "{}");
            Assert.Equal("catalog_stale", await CodeAsync(AiSpecialist.ProductResolver, AiProviderKind.OpenRouter, "acme/vision-model"));
            Assert.True(store.GetProviders().Single(row => row.Kind == AiProviderKind.OpenRouter).Stale);
            Assert.StartsWith("ai-", await store.PinCurrentAsync(default), StringComparison.Ordinal);
        }
        finally { await RestoreFakeAsync(fakeOnly, account.Id, stamp); }
    }

    [PostgresFact]
    public async Task Sparky_and_openrouter_pins_in_one_stored_snapshot_are_usable_only_while_both_providers_are_available()
    {
        var account = await CreateAdminAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var stamp = (await scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>().FindByIdAsync(account.Id.ToString()))!.SecurityStamp;
        var clock = new OpenRouterTests.ManualClock();
        (string, string?)[] sparky =
        [
            ("Ai:Mode", "Sparky"), ("Ai:Sparky:BaseUrl", "https://sparky.example.test/v1"), ("Ai:Sparky:ApiKey", "x"),
            ("Ai:Sparky:Models:0:Alias", "local"), ("Ai:Sparky:Models:0:Id", "local"), ("Ai:Sparky:Models:0:Specialists:0", "ReceiptTranscriber")
        ];
        var mixed = StoreFor(db, [.. sparky, .. CloudConfig], null, clock);
        var sparkyOnly = StoreFor(db, sparky, null, clock);
        var cloudOnly = StoreFor(db, [("Ai:Mode", "OpenRouter"), ("Ai:OpenRouter:ApiKey", "k-not-real")], null, clock);
        var fakeOnly = StoreFor(db, [], null, clock);
        try
        {
            await RestoreFakeAsync(fakeOnly, account.Id, stamp);
            var version = (await fakeOnly.GetAsync(default)).Version;
            const string profiles = """
                [{"specialist":"ReceiptTranscriber","provider":"Sparky","model":"local","serverModelId":"local","structuredOutput":false,"version":"v"},
                 {"specialist":"ReceiptExtractor","provider":"OpenRouter","model":"acme/text-model:free","serverModelId":"acme/text-model:free","structuredOutput":true,"version":"v"}]
                """;
            db.Set<AiConfigurationRevision>().Add(new AiConfigurationRevision
            {
                Id = Guid.NewGuid(), Version = version + 1, ActorId = account.Id, ProfilesJson = profiles, CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();

            Assert.StartsWith("ai-", await mixed.PinCurrentAsync(default), StringComparison.Ordinal);
            Assert.Equal("ai-unconfigured-v1", await sparkyOnly.PinCurrentAsync(default));
            Assert.Equal("ai-unconfigured-v1", await cloudOnly.PinCurrentAsync(default));
            Assert.Equal("ai-unconfigured-v1", await fakeOnly.PinCurrentAsync(default));
            Assert.StartsWith("ai-", await sparkyOnly.PinCurrentAsync([AiSpecialist.ReceiptTranscriber], default), StringComparison.Ordinal);
            Assert.Equal([true, true], mixed.GetProviders().Where(row => row.Kind != AiProviderKind.Fake).Select(row => row.Available));
            var selections = (await mixed.GetAsync(default)).Selections;
            Assert.Equal(AiProviderKind.Sparky, selections.Single(row => row.Specialist == AiSpecialist.ReceiptTranscriber).Provider);
            Assert.Equal(AiProviderKind.OpenRouter, selections.Single(row => row.Specialist == AiSpecialist.ReceiptExtractor).Provider);
        }
        finally { await RestoreFakeAsync(fakeOnly, account.Id, stamp); }
    }

    private async Task<IdentityDatabase.TestAccount> CreateAdminAsync()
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
        return account;
    }

    private static async Task<ProcessingExecution> CreateRunningJobAsync(BasketDbContext db, ReceiptProcessingQueue queue,
        IdentityDatabase.TestAccount actor, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = actor.WorkspaceId!.Value, CreatedAt = now };
        var draft = new ReceiptDraft
        {
            Id = Guid.NewGuid(), ReceiptId = receipt.Id, WorkspaceId = receipt.WorkspaceId, Status = ReceiptDraftStatus.Processing,
            CreatedAt = now, UpdatedAt = now
        };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        db.ReceiptDrafts.Add(draft);
        await db.SaveChangesAsync(cancellationToken);
        receipt.WorkingDraftId = draft.Id;
        var jobId = await queue.AddAsync(draft, actor.Id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Simulate the already-tested T10 Quartz start, keeping the actual budget transaction in the harness path.
        var deadline = now.AddMinutes(10);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE processing.jobs SET status = 'Running', checkpoint = 'Started', execution_generation = 1,
                next_attempt_at = NULL, deadline_at = {deadline}, call_budget = 1
            WHERE id = {jobId} AND workspace_id = {actor.WorkspaceId}
            """, cancellationToken);
        var pinned = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == jobId)
            .Select(row => row.ConfigurationVersion).SingleAsync(cancellationToken);
        return new ProcessingExecution(jobId, receipt.WorkspaceId, draft.Id, 1, 1, 0, deadline, pinned, ProcessingCheckpoint.Started);
    }

    private static async Task<HttpResponseMessage> SaveAsync(HttpClient client, string specialist, string model, string version,
        string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/admin/ai/specialists/{specialist}")
            { Content = JsonContent.Create(new { model }) };
        request.Headers.IfMatch.Add(new EntityTagHeaderValue(version));
        if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }
}
