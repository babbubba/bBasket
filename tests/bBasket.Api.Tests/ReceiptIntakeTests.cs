using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Quartz;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptIntakeTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Manual_receipt_replays_canonical_payload_and_edits_a_scoped_version_without_a_job()
    {
        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, factory.AccountA);
        await IdentityHttpTests.LoginAsync(b, factory.AccountB);
        var tokenA = await IdentityHttpTests.GetCsrfAsync(a);
        var tokenB = await IdentityHttpTests.GetCsrfAsync(b);
        var number = Key();
        var key = Key();
        using var created = await SendAsync(a, HttpMethod.Post, "/api/v1/receipts", Manual(number, "2.5"), tokenA, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = await JsonAsync(created);
        var receiptId = original.GetProperty("receiptId").GetGuid();
        var draft = DraftUrl(original);
        Assert.Equal(draft, created.Headers.Location!.OriginalString);
        Assert.Equal("\"1\"", created.Headers.ETag!.Tag);
        Assert.Equal(JsonValueKind.Null, original.GetProperty("jobId").ValueKind);

        using var replay = await SendAsync(a, HttpMethod.Post, "/api/v1/receipts", Manual(number, "2.50"), tokenA, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(created.Headers.Location, replay.Headers.Location);
        Assert.Equal(created.Headers.ETag, replay.Headers.ETag);
        Assert.Equal(await created.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        using var conflict = await SendAsync(a, HttpMethod.Post, "/api/v1/receipts", Manual(number, "3.00"), tokenA, key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("idempotency_conflict", (await JsonAsync(conflict)).GetProperty("code").GetString());
        using var foreignRead = await b.GetAsync(draft);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);

        using var localRead = await a.GetAsync(draft);
        Assert.True(localRead.Headers.CacheControl?.NoStore);
        var line = (await JsonAsync(localRead)).GetProperty("lines")[0];
        var lineIdentityId = line.GetProperty("lineIdentityId").GetGuid();
        Assert.Equal("Manual", line.GetProperty("quantitySource").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("rawText").ValueKind);
        Assert.NotEqual(Guid.Empty, line.GetProperty("manualSourceFragmentId").GetGuid());
        var edit = new { lines = new[] { new { lineIdentityId, description = "Synthetic edit", kind = "Product", quantity = "2" } } };
        using var missing = await SendAsync(a, HttpMethod.Patch, draft, edit, tokenA);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        using var before = await SendAsync(b, HttpMethod.Patch, draft, edit, tokenB, version: "\"1\"");
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        using var updated = await SendAsync(a, HttpMethod.Patch, draft, edit, tokenA, version: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag!.Tag);
        Assert.Equal(lineIdentityId, (await JsonAsync(updated)).GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid());
        using var stale = await SendAsync(a, HttpMethod.Patch, draft, edit, tokenA, version: "\"1\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var separate = await SendAsync(b, HttpMethod.Post, "/api/v1/receipts", Manual(number, "2.5"), tokenB, key);
        Assert.Equal(HttpStatusCode.Created, separate.StatusCode);
        var other = await JsonAsync(separate);
        Assert.NotEqual(receiptId, other.GetProperty("receiptId").GetGuid());
        Assert.Equal(JsonValueKind.Null, other.GetProperty("duplicate").ValueKind);

        await using var scope = factory.Services.CreateAsyncScope();
        var workspace = factory.AccountA.WorkspaceId!.Value;
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.False(await db.ProcessingJobs.AnyAsync(row => row.ReceiptId == receiptId));
        Assert.Equal(FragmentOrigin.Manual, await db.RawPrintedFragments.Where(row =>
            row.ReceiptId == receiptId).Select(row => row.Origin).SingleAsync());

        var inFlightKey = Key();
        var keyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(inFlightKey)));
        var lockKey = $"{workspace:N}:{factory.AccountA.Id:N}:manual:{keyHash}";
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 13))");
            using var concurrent = await SendAsync(a, HttpMethod.Post, "/api/v1/receipts", Manual(Key(), "2.50"), tokenA, inFlightKey);
            Assert.Equal(HttpStatusCode.Conflict, concurrent.StatusCode);
            Assert.Equal("idempotency_in_progress", (await JsonAsync(concurrent)).GetProperty("code").GetString());
            Assert.Equal(TimeSpan.FromSeconds(1), concurrent.Headers.RetryAfter?.Delta);
        }
        Assert.False(await db.ReceiptOperations.AnyAsync(row => row.KeyHash == keyHash));
    }

    [PostgresFact]
    public async Task Complete_upload_is_atomic_and_the_application_job_survives_a_missing_Quartz_trigger()
    {
        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, factory.AccountA);
        await IdentityHttpTests.LoginAsync(b, factory.AccountB);
        var token = await IdentityHttpTests.GetCsrfAsync(a);
        var manualStage = await StageAsync(a, token, includeExif: false);
        var payload = new { mode = "Manual", pageHashes = new[] { manualStage.Hash }, receipt = Manual(Key(), "2.50") };
        var manualKey = Key();
        using var invalid = await SendAsync(a, HttpMethod.Post, manualStage.Location + "/complete",
            new { mode = "Manual", pageHashes = new[] { new string('0', 64) } }, token, manualKey, "\"2\"");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        using var stillOpen = await a.GetAsync(manualStage.Location);
        Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);
        using var manual = await SendAsync(a, HttpMethod.Post, manualStage.Location + "/complete", payload, token, manualKey, "\"2\"");
        Assert.Equal(HttpStatusCode.Created, manual.StatusCode);
        var manualBody = await JsonAsync(manual);
        Assert.Equal(JsonValueKind.Null, manualBody.GetProperty("jobId").ValueKind);
        using var manualDraft = await a.GetAsync(DraftUrl(manualBody));
        var href = (await JsonAsync(manualDraft)).GetProperty("images")[0].GetProperty("href").GetString();
        using var original = await a.GetAsync(href);
        Assert.Equal(manualStage.Bytes, await original.Content.ReadAsByteArrayAsync());
        using var hidden = await b.GetAsync(href);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var aiStage = await StageAsync(a, token, includeExif: true);
        var aiPayload = new { mode = "Ai", pageHashes = new[] { aiStage.Hash } };
        var aiKey = Key();
        var scheduler = await factory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Standby();
        try
        {
            using var queued = await SendAsync(a, HttpMethod.Post, aiStage.Location + "/complete", aiPayload, token, aiKey, "\"2\"");
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            var body = await JsonAsync(queued);
            var jobId = body.GetProperty("jobId").GetGuid();
            Assert.Equal($"/api/v1/jobs/{jobId}", queued.Headers.Location!.OriginalString);
            using var reply = await SendAsync(a, HttpMethod.Post, aiStage.Location + "/complete", aiPayload, token, aiKey, "\"2\"");
            Assert.Equal(HttpStatusCode.Accepted, reply.StatusCode);
            Assert.Equal(await queued.Content.ReadAsStringAsync(), await reply.Content.ReadAsStringAsync());
            Assert.Equal(queued.Headers.ETag, reply.Headers.ETag);
            using var changedVersion = await SendAsync(a, HttpMethod.Post, aiStage.Location + "/complete", aiPayload, token, aiKey, "\"1\"");
            Assert.Equal(HttpStatusCode.Conflict, changedVersion.StatusCode);
            Assert.Equal("idempotency_conflict", (await JsonAsync(changedVersion)).GetProperty("code").GetString());
            using var job = await a.GetAsync(queued.Headers.Location);
            Assert.Equal("Queued", (await JsonAsync(job)).GetProperty("status").GetString());
            using var privateJob = await b.GetAsync(queued.Headers.Location);
            Assert.Equal(HttpStatusCode.NotFound, privateJob.StatusCode);

            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var id = body.GetProperty("receiptId").GetGuid();
            Assert.Equal(jobId, await db.ProcessingJobs.Where(row => row.ReceiptId == id).Select(row => row.Id).SingleAsync());
            Assert.Equal(1, await db.ReceiptImages.CountAsync(row => row.ReceiptId == id));

            Assert.True(await scheduler.UnscheduleJob(new TriggerKey($"{jobId:N}/1/1", "processing")));
            await scheduler.Start();
            await scheduler.TriggerJob(new JobKey("reconcile", "processing-maintenance"));
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (await db.ProcessingJobs.AnyAsync(row => row.Id == jobId && row.Status == ProcessingJobStatus.Succeeded)) break;
                await Task.Delay(100);
            }
            Assert.True(await db.ProcessingJobs.AnyAsync(row => row.Id == jobId && row.Status == ProcessingJobStatus.Succeeded));
        }
        finally
        {
            await scheduler.Start();
        }
    }

    [PostgresFact]
    public async Task Duplicate_resolutions_are_audited_and_merge_attaches_only_unique_pages()
    {
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, factory.AccountA);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var number = Key();
        var target = await CompleteManualAsync(client, token, number, includeExif: false);
        var targetId = target.GetProperty("receiptId").GetGuid();

        using var kept = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", Manual(number, "2.50"), token, Key());
        var keepBody = await JsonAsync(kept);
        Assert.True(keepBody.GetProperty("duplicate").GetProperty("pending").GetBoolean());
        var keepKey = Key();
        var keepInput = new { decision = "KeepBoth", candidateReceiptId = targetId, reason = "Fixture keep" };
        using var keep = await SendAsync(client, HttpMethod.Post, DraftUrl(keepBody) + "/duplicate-decision", keepInput, token, keepKey, "\"1\"");
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        Assert.False((await JsonAsync(keep)).GetProperty("duplicate").GetProperty("pending").GetBoolean());
        using var keepReplay = await SendAsync(client, HttpMethod.Post, DraftUrl(keepBody) + "/duplicate-decision", keepInput, token, keepKey, "\"1\"");
        Assert.Equal(await keep.Content.ReadAsStringAsync(), await keepReplay.Content.ReadAsStringAsync());

        using var discarded = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", Manual(number, "2.50"), token, Key());
        var discardBody = await JsonAsync(discarded);
        using var discard = await SendAsync(client, HttpMethod.Post, DraftUrl(discardBody) + "/duplicate-decision",
            new { decision = "DiscardDuplicate", candidateReceiptId = targetId, reason = "Fixture discard" }, token, Key(), "\"1\"");
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
        using var cancelled = await client.GetAsync(DraftUrl(discardBody));
        Assert.Equal("Cancelled", (await JsonAsync(cancelled)).GetProperty("status").GetString());

        var staged = await StageAsync(client, token, includeExif: false);
        var extra = ReceiptStorageTests.MakeReceipt(includeExif: true);
        using var page = await ReceiptStorageTests.PutAsync(client, staged.Location, extra, token, version: "\"2\"", pageIndex: 1);
        Assert.Equal(HttpStatusCode.NoContent, page.StatusCode);
        var manifest = new[] { staged.Hash, Convert.ToHexStringLower(SHA256.HashData(extra)) };
        using var sourceCompleted = await SendAsync(client, HttpMethod.Post, staged.Location + "/complete",
            new { mode = "Manual", pageHashes = manifest, receipt = Manual(number, "2.50") }, token, Key(), "\"3\"");
        Assert.Equal(HttpStatusCode.Created, sourceCompleted.StatusCode);
        var source = await JsonAsync(sourceCompleted);
        var mergeInput = new { decision = "MergePages", candidateReceiptId = targetId, reason = "Fixture merge", expectedCandidateDraftVersion = 1 };
        using var merge = await SendAsync(client, HttpMethod.Post, DraftUrl(source) + "/duplicate-decision", mergeInput, token, Key(), "\"1\"");
        Assert.Equal(HttpStatusCode.OK, merge.StatusCode);
        using var merged = await client.GetAsync(DraftUrl(target));
        Assert.Equal(2, (await JsonAsync(merged)).GetProperty("images").GetArrayLength());
        Assert.Equal("\"2\"", merged.Headers.ETag!.Tag);
        using var retained = await client.GetAsync(DraftUrl(source));
        Assert.Equal(2, (await JsonAsync(retained)).GetProperty("images").GetArrayLength());

        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var audits = await db.ReceiptDuplicateAudits.Where(row => row.CandidateReceiptId == targetId).ToArrayAsync();
        Assert.Equal(3, audits.Length);
        Assert.Equal(1, Assert.Single(audits, row => row.Resolution == ReceiptDuplicateResolution.MergePages).PagesMerged);
        var attemptedChange = await Assert.ThrowsAsync<PostgresException>(() => db.ReceiptDuplicateAudits
            .Where(row => row.CandidateReceiptId == targetId)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Reason, "Synthetic changed")));
        Assert.Equal("ck_receipt_duplicate_audit_immutable", attemptedChange.ConstraintName);
    }

    private static object Manual(string number, string total) => new
    {
        header = new { merchantName = "Synthetic merchant", merchantAddress = "Synthetic street", receiptNumber = number,
            purchaseDate = "2026-11-30", currency = "EUR", declaredTotal = total },
        lines = new[] { new { description = "Fixture", kind = "Product", quantity = "1", unitPrice = total, lineAmount = total } }
    };

    private static async Task<JsonElement> CompleteManualAsync(HttpClient client, string token, string number, bool includeExif)
    {
        var stage = await StageAsync(client, token, includeExif);
        using var completed = await SendAsync(client, HttpMethod.Post, stage.Location + "/complete",
            new { mode = "Manual", pageHashes = new[] { stage.Hash }, receipt = Manual(number, "2.50") }, token, Key(), "\"2\"");
        Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
        return await JsonAsync(completed);
    }

    private static async Task<(string Location, string Hash, byte[] Bytes)> StageAsync(HttpClient client, string token, bool includeExif)
    {
        using var stage = await ReceiptStorageTests.CreateAsync(client, token, Key());
        Assert.Equal(HttpStatusCode.Created, stage.StatusCode);
        var location = stage.Headers.Location!.OriginalString;
        var bytes = ReceiptStorageTests.MakeReceipt(includeExif);
        using var page = await ReceiptStorageTests.PutAsync(client, location, bytes, token);
        Assert.Equal(HttpStatusCode.NoContent, page.StatusCode);
        return (location, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object payload,
        string token, string? key = null, string? version = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string DraftUrl(JsonElement body) =>
        $"/api/v1/receipts/{body.GetProperty("receiptId").GetGuid()}/drafts/{body.GetProperty("draftId").GetGuid()}";

    private static string Key() => Guid.NewGuid().ToString("N");
}
