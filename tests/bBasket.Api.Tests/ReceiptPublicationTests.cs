using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptPublicationTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Confirm_and_revise_are_versioned_idempotent_and_preserve_private_history_and_lineage()
    {
        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, factory.AccountA);
        await IdentityHttpTests.LoginAsync(b, factory.AccountB);
        var token = await IdentityHttpTests.GetCsrfAsync(a);
        var created = await CreateAsync(a, token, "8.00", [Line("Kept", "5.00"), Line("Will split", "3.00")]);
        var receiptId = created.GetProperty("receiptId").GetGuid();
        var receiptUrl = $"/api/v1/receipts/{receiptId}";
        var firstDraft = DraftUrl(created);
        var firstView = await ReadAsync(a, firstDraft);
        var kept = firstView.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        var split = firstView.GetProperty("lines")[1].GetProperty("lineIdentityId").GetGuid();
        using var ready = await a.GetAsync(firstDraft + "/review");
        Assert.Equal("\"1\"", ready.Headers.ETag?.Tag);
        Assert.True((await BodyAsync(ready)).GetProperty("canConfirmNormally").GetBoolean());

        using var stale = await SendAsync(a, firstDraft + "/confirm", new { }, token, "2");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var wrongBase = await SendAsync(a, firstDraft + "/confirm",
            new { basePublishedRevisionId = Guid.NewGuid() }, token, "1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, wrongBase.StatusCode);
        var confirmKey = Key();
        var concurrent = await Task.WhenAll(
            SendAsync(a, firstDraft + "/confirm", new { }, token, "1", confirmKey),
            SendAsync(a, firstDraft + "/confirm", new { mode = "Normal" }, token, "1", confirmKey));
        using var confirmed = concurrent.First(response => response.StatusCode == HttpStatusCode.Created);
        using var other = concurrent.Single(response => !ReferenceEquals(response, confirmed));
        if (other.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.Equal("idempotency_in_progress", (await BodyAsync(other)).GetProperty("code").GetString());
            Assert.Equal(TimeSpan.FromSeconds(1), other.Headers.RetryAfter?.Delta);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Created, other.StatusCode);
            Assert.Equal(await confirmed.Content.ReadAsStringAsync(), await other.Content.ReadAsStringAsync());
        }
        using var replay = await SendAsync(a, firstDraft + "/confirm", new { mode = "Normal" }, token, "1", confirmKey);
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        Assert.Equal("\"2\"", confirmed.Headers.ETag?.Tag);
        var first = await BodyAsync(confirmed);
        var revision1 = first.GetProperty("revisionId").GetGuid();
        var revisionUrl = confirmed.Headers.Location!.OriginalString;
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(confirmed.Headers.Location, replay.Headers.Location);
        Assert.Equal(confirmed.Headers.ETag, replay.Headers.ETag);
        Assert.Equal(await confirmed.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        using var foreign = await b.GetAsync(revisionUrl);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var firstRevision = await ReadAsync(a, revisionUrl);
        Assert.Equal("8.00", firstRevision.GetProperty("computedDue").GetString());
        Assert.Equal("5.00", firstRevision.GetProperty("lines")[0].GetProperty("netAmount").GetString());
        Assert.Equal(kept, firstRevision.GetProperty("lines")[0].GetProperty("line").GetProperty("lineIdentityId").GetGuid());

        using var revisionDraft = await SendAsync(a, receiptUrl + "/revise", new { reason = "Fixture correction" }, token, "2");
        Assert.Equal(HttpStatusCode.Created, revisionDraft.StatusCode);
        var working = await BodyAsync(revisionDraft);
        var secondDraft = DraftUrl(working);
        Assert.Equal(revision1, (await ReadAsync(a, receiptUrl)).GetProperty("publishedRevisionId").GetGuid());
        var baseline = await ReadAsync(a, secondDraft);
        Assert.Equal(revision1, baseline.GetProperty("basePublishedRevisionId").GetGuid());
        Assert.Equal(split, baseline.GetProperty("lines")[1].GetProperty("lineIdentityId").GetGuid());
        using var edited = await SendAsync(a, secondDraft, new
        {
            lines = new[] { Line("Kept", "5.00", kept), Line("Split 1", "1.00"), Line("Split 2", "2.00") }
        }, token, "1", method: HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var lines = (await BodyAsync(edited)).GetProperty("lines");
        var lineage = lines.EnumerateArray().Skip(1).Select(line => new
        {
            oldLineIdentityId = split, newLineIdentityId = line.GetProperty("lineIdentityId").GetGuid(),
            relation = "Split", reason = "Fixture split"
        }).ToArray();
        using var corrected = await SendAsync(a, secondDraft + "/confirm",
            new { basePublishedRevisionId = revision1, lineage }, token, "2");
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        var revision2 = (await BodyAsync(corrected)).GetProperty("revisionId").GetGuid();
        var active = await ReadAsync(a, corrected.Headers.Location!.OriginalString);
        Assert.Equal(revision1, active.GetProperty("previousRevisionId").GetGuid());
        Assert.Equal(2, active.GetProperty("lineage").GetArrayLength());
        Assert.Equal(kept, active.GetProperty("lines")[0].GetProperty("line").GetProperty("lineIdentityId").GetGuid());
        Assert.Equal(2, (await ReadAsync(a, revisionUrl)).GetProperty("lines").GetArrayLength());

        var history = await ReadAsync(a, receiptUrl + "/revisions?limit=1");
        Assert.Equal(revision2, history.GetProperty("items")[0].GetProperty("revisionId").GetGuid());
        Assert.Equal(2, history.GetProperty("nextBefore").GetInt32());
        var older = await ReadAsync(a, receiptUrl + "/revisions?before=2");
        Assert.Equal(revision1, older.GetProperty("items")[0].GetProperty("revisionId").GetGuid());
        await CreateAsync(a, token, "1.00", [Line("Second fixture for cursor", "1.00")]);
        var list = await ReadAsync(a, "/api/v1/receipts?limit=1");
        var cursor = list.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));
        var next = await ReadAsync(a, "/api/v1/receipts?limit=1&cursor=" + Uri.EscapeDataString(cursor));
        Assert.NotEqual(list.GetProperty("items")[0].GetProperty("receiptId").GetGuid(),
            next.GetProperty("items")[0].GetProperty("receiptId").GetGuid());

        await using var scope = DbScope(factory.AccountA);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var states = await db.PriceObservationSources.Where(row => row.ReceiptId == receiptId).ToArrayAsync();
        Assert.Equal(2, states.Count(row => row.RevisionId == revision1 && row.Status == PriceSourceStatus.Withdrawn));
        Assert.Equal(3, states.Count(row => row.RevisionId == revision2 && row.Status == PriceSourceStatus.PendingIdentity));
        Assert.Equal(3, await db.ReceiptLifecycleAudits.CountAsync(row => row.ReceiptId == receiptId));

        using var mergeDraft = await SendAsync(a, receiptUrl + "/revise", new { reason = "Fixture merge" }, token, "4");
        Assert.Equal(HttpStatusCode.Created, mergeDraft.StatusCode);
        var mergeUrl = DraftUrl(await BodyAsync(mergeDraft));
        using var editedMerge = await SendAsync(a, mergeUrl,
            new { lines = new[] { Line("Kept", "5.00", kept), Line("Merged", "3.00") } }, token, "1", method: HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.OK, editedMerge.StatusCode);
        var mergedIdentity = (await BodyAsync(editedMerge)).GetProperty("lines")[1].GetProperty("lineIdentityId").GetGuid();
        var merge = lineage.Select(row => new
        {
            oldLineIdentityId = row.newLineIdentityId, newLineIdentityId = mergedIdentity, relation = "Merge", reason = "Fixture merge"
        }).ToArray();
        using var merged = await SendAsync(a, mergeUrl + "/confirm", new { basePublishedRevisionId = revision2, lineage = merge }, token, "2");
        Assert.Equal(HttpStatusCode.Created, merged.StatusCode);
        var mergedRevision = await ReadAsync(a, merged.Headers.Location!.OriginalString);
        Assert.Equal(revision2, mergedRevision.GetProperty("previousRevisionId").GetGuid());
        Assert.All(mergedRevision.GetProperty("lineage").EnumerateArray(), row =>
        {
            Assert.Equal("Merge", row.GetProperty("relation").GetString());
            Assert.Equal(mergedIdentity, row.GetProperty("newLineIdentityId").GetGuid());
        });
        Assert.Equal(2, mergedRevision.GetProperty("lineage").GetArrayLength());
    }

    [PostgresFact]
    public async Task Discrepancy_requires_the_live_grant_and_reason_and_is_excluded_from_price_sources()
    {
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, factory.AccountB);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var created = await CreateAsync(client, token, "2.51", [Line("Fixture", "2.50")]);
        var receiptId = created.GetProperty("receiptId").GetGuid();
        var draft = DraftUrl(created);
        using var normal = await SendAsync(client, draft + "/confirm", new { }, token, "1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, normal.StatusCode);
        Assert.Equal("-0.01", (await BodyAsync(normal)).GetProperty("review").GetProperty("declaredTotalDifference").GetString());
        using var disallowed = await SendAsync(client, draft + "/confirm",
            new { mode = "Discrepancy", reason = "Fixture signed exception" }, token, "1");
        Assert.Equal(HttpStatusCode.Forbidden, disallowed.StatusCode);

        await using var scope = DbScope(factory.AccountB);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var userId = factory.AccountB.Id;
        db.AccountGrants.Add(new AccountGrant { UserId = userId, Capability = AccountCapability.ConfirmReceiptDiscrepancy });
        await db.SaveChangesAsync();
        try
        {
            using var reasonRequired = await SendAsync(client, draft + "/confirm", new { mode = "Discrepancy" }, token, "1");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, reasonRequired.StatusCode);
            using var allowed = await SendAsync(client, draft + "/confirm",
                new { mode = "Discrepancy", reason = "Fixture signed exception" }, token, "1");
            Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
            Assert.Equal("Discrepancy", (await BodyAsync(allowed)).GetProperty("reconciliationStatus").GetString());
            Assert.Equal(PriceSourceStatus.Ineligible, await db.PriceObservationSources.Where(row => row.ReceiptId == receiptId)
                .Select(row => row.Status).SingleAsync());
        }
        finally
        {
            await db.AccountGrants.Where(row => row.UserId == userId &&
                row.Capability == AccountCapability.ConfirmReceiptDiscrepancy).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task Reprocess_preserves_published_content_and_void_fences_even_a_running_job()
    {
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, factory.AccountA);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        using var stage = await ReceiptStorageTests.CreateAsync(client, token, Key());
        Assert.Equal(HttpStatusCode.Created, stage.StatusCode);
        var pageUrl = stage.Headers.Location!.OriginalString;
        var bytes = ReceiptStorageTests.MakeReceipt(includeExif: false);
        using var page = await ReceiptStorageTests.PutAsync(client, pageUrl, bytes, token);
        Assert.Equal(HttpStatusCode.NoContent, page.StatusCode);
        using var manual = await SendAsync(client, pageUrl + "/complete", new
        {
            mode = "Manual", pageHashes = new[] { Convert.ToHexStringLower(SHA256.HashData(bytes)) },
            receipt = Manual("2.50", [Line("Fixture original", "2.50")])
        }, token, "2");
        Assert.Equal(HttpStatusCode.Created, manual.StatusCode);
        var created = await BodyAsync(manual);
        var receiptId = created.GetProperty("receiptId").GetGuid();
        var receipt = $"/api/v1/receipts/{receiptId}";
        using var confirmed = await SendAsync(client, DraftUrl(created) + "/confirm", new { }, token, "1");
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        var published = confirmed.Headers.Location!.OriginalString;
        var snapshot = await ReadAsync(client, published);
        var imageUrl = snapshot.GetProperty("images")[0].GetProperty("href").GetString();
        using var original = await client.GetAsync(imageUrl);
        Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync());
        using var revised = await SendAsync(client, receipt + "/revise", new { reason = "Fixture working draft" }, token, "2");
        Assert.Equal(HttpStatusCode.Created, revised.StatusCode);
        var previous = await BodyAsync(revised);
        var previousUrl = DraftUrl(previous);
        var previousLine = (await ReadAsync(client, previousUrl)).GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        using var edited = await SendAsync(client, previousUrl,
            new { lines = new[] { Line("Saved original working edit", "2.50", previousLine) } }, token, "1", method: HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var scheduler = await factory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var workspace = factory.AccountA.WorkspaceId!.Value;
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(workspace, (_, _) => Task.FromResult(new AiProviderResult("{", null)));
        try
        {
            var reprocessKey = Key();
            var reprocessInput = new { reason = "Fixture reprocess" };
            using var processing = await SendAsync(client, receipt + "/reprocess", reprocessInput, token, "3", reprocessKey);
            Assert.Equal(HttpStatusCode.Accepted, processing.StatusCode);
            var pending = await BodyAsync(processing);
            var jobId = pending.GetProperty("jobId").GetGuid();
            var jobUrl = processing.Headers.Location!.OriginalString;
            Assert.Equal($"/api/v1/jobs/{jobId}", jobUrl);
            Assert.Equal(previous.GetProperty("draftId").GetGuid(), pending.GetProperty("previousDraftId").GetGuid());
            Assert.Equal(snapshot.GetProperty("revisionId").GetGuid(), pending.GetProperty("publishedRevisionId").GetGuid());
            Assert.Equal("Failed", await WaitForTerminalJobAsync(client, jobUrl));
            using var replay = await SendAsync(client, receipt + "/reprocess", reprocessInput, token, "3", reprocessKey);
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.Equal(jobId, (await BodyAsync(replay)).GetProperty("jobId").GetGuid());
            var working = await ReadAsync(client, DraftUrl(pending));
            // Nothing was read: the new draft is Failed (retry or manual entry), never an ordinary empty review.
            Assert.Equal("Failed", working.GetProperty("status").GetString());
            Assert.Equal("Failed", working.GetProperty("extractionOutcome").GetString());
            Assert.Equal("InvalidOutput", working.GetProperty("extractionErrorCode").GetString());
            Assert.Equal(1, working.GetProperty("images").GetArrayLength());
            Assert.Equal(0, working.GetProperty("lines").GetArrayLength());
            Assert.Equal("2.50", (await ReadAsync(client, published)).GetProperty("computedDue").GetString());
            var superseded = await ReadAsync(client, previousUrl);
            Assert.Equal("Superseded", superseded.GetProperty("status").GetString());
            Assert.Equal("Saved original working edit", superseded.GetProperty("lines")[0].GetProperty("description").GetString());

            await scheduler.Standby();
            using var recovery = await SendAsync(client, receipt + "/reprocess", new { reason = "Fixture recovery" }, token, "4");
            Assert.Equal(HttpStatusCode.Accepted, recovery.StatusCode);
            var replacement = await BodyAsync(recovery);
            Assert.Equal(pending.GetProperty("draftId").GetGuid(), replacement.GetProperty("previousDraftId").GetGuid());
            Assert.Equal(snapshot.GetProperty("revisionId").GetGuid(), replacement.GetProperty("publishedRevisionId").GetGuid());
            jobId = replacement.GetProperty("jobId").GetGuid();
            var draftId = replacement.GetProperty("draftId").GetGuid();
            await using var scope = DbScope(factory.AccountA);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE processing.jobs SET status='Running', execution_generation=1, next_attempt_at=NULL
                WHERE id={jobId} AND workspace_id={workspace}
                """);
            var voidKey = Key();
            using var voided = await SendAsync(client, receipt + "/void", new { reason = "Fixture void" }, token, "5", voidKey);
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
            Assert.Equal("Voided", (await BodyAsync(voided)).GetProperty("status").GetString());
            using var retry = await SendAsync(client, receipt + "/void", new { reason = "Fixture void" }, token, "5", voidKey);
            Assert.Equal(await voided.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
            using var resurrect = await SendAsync(client, receipt + "/reprocess", new { reason = "Fixture rejected" }, token, "6");
            Assert.Equal(HttpStatusCode.Conflict, resurrect.StatusCode);
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == jobId);
            Assert.Equal((ProcessingJobStatus.Cancelled, 2L), (job.Status, job.ExecutionGeneration));
            Assert.Equal(ReceiptDraftStatus.Cancelled, await db.ReceiptDrafts.Where(row => row.Id == draftId)
                .Select(row => row.Status).SingleAsync());
            Assert.True(await db.PriceObservationSources.AnyAsync(row => row.ReceiptId == receiptId && row.Status == PriceSourceStatus.Withdrawn));
            var audit = await ReadAsync(client, published);
            Assert.Equal("Voided", audit.GetProperty("receiptStatus").GetString());
            Assert.Equal("2.50", audit.GetProperty("computedDue").GetString());
        }
        finally
        {
            fixtures.Remove(workspace);
            await scheduler.Start();
        }
    }

    private static async Task<string?> WaitForTerminalJobAsync(HttpClient client, string url)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(75));
        do
        {
            var job = await client.GetFromJsonAsync<JsonElement>(url, deadline.Token);
            var status = job.GetProperty("status").GetString();
            if (status is "Succeeded" or "Failed" or "Cancelled") return status;
        } while (await timer.WaitForNextTickAsync(deadline.Token));
        return null;
    }

    private AsyncServiceScope DbScope(IdentityDatabase.TestAccount account)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(account.WorkspaceId!.Value);
        return scope;
    }

    private static object Manual(string total, object[] lines) => new
    {
        header = new { merchantName = "Synthetic shop", merchantAddress = "Synthetic location",
            purchaseDate = "2026-11-30", currency = "EUR", receiptNumber = Key(), declaredTotal = total },
        lines
    };

    private static object Line(string description, string amount, Guid? lineIdentityId = null)
        => new { description, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = amount, lineAmount = amount, lineIdentityId };

    private static async Task<JsonElement> CreateAsync(HttpClient client, string token, string total, object[] lines)
    {
        using var response = await SendAsync(client, "/api/v1/receipts", Manual(total, lines), token, version: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        return await BodyAsync(response);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object payload, string token,
        string? version, string? key = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", key ?? Key());
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();
    private static string DraftUrl(JsonElement body)
        => $"/api/v1/receipts/{body.GetProperty("receiptId").GetGuid()}/drafts/{body.GetProperty("draftId").GetGuid()}";
    private static string Key() => Guid.NewGuid().ToString("N");
}
