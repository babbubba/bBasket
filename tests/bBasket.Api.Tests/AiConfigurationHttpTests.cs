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
