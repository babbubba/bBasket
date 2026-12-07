using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// P3: an extraction that read nothing ends as a failed draft with a specific cause, never as an ordinary empty review; a partial
/// failure stays an incomplete review; nothing the owner entered or published is lost. P5: the reprocess preview.
/// </summary>
public sealed partial class ReceiptExtractionTests
{
    public static TheoryData<string, string> FailureCauses => new()
    {
        { nameof(AiFailureCode.ReasoningBudgetExhausted), nameof(ProcessingError.ReasoningBudgetExhausted) },
        { nameof(AiFailureCode.Truncated), nameof(ProcessingError.ExtractionTruncated) },
        { nameof(AiFailureCode.InvalidSchema), nameof(ProcessingError.InvalidOutput) },
        { nameof(AiFailureCode.MalformedOutput), nameof(ProcessingError.InvalidOutput) },
        { nameof(AiFailureCode.InvalidOutputReference), nameof(ProcessingError.InvalidOutput) },
        { nameof(AiFailureCode.Unavailable), nameof(ProcessingError.ProviderFailure) },
        { nameof(AiFailureCode.UnsupportedCapability), nameof(ProcessingError.ProviderFailure) },
        { nameof(AiFailureCode.RateLimited), nameof(ProcessingError.ProviderFailure) },
        { nameof(AiFailureCode.ContextLimit), nameof(ProcessingError.ProviderFailure) },
        { nameof(AiFailureCode.NoCompliantEndpoint), nameof(ProcessingError.NoCompliantEndpoint) }
    };

    [PostgresTheory]
    [MemberData(nameof(FailureCauses))]
    public async Task A_failed_extraction_names_its_cause_and_leaves_a_failed_draft_without_lines(string failure, string expected)
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(
            AiProviderResult.Failed(new AiFailure(Enum.Parse<AiFailureCode>(failure)))));
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(expected, (await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId)).LastError?.ToString());
            Assert.Equal(ReceiptDraftStatus.Failed, await db.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            Assert.False(await db.ReceiptLineVersions.AnyAsync(row => row.DraftId == run.DraftId));
            Assert.False(await db.RawPrintedFragments.AnyAsync(row => row.DraftId == run.DraftId));

            var job = await client.GetFromJsonAsync<JsonElement>($"/api/v1/jobs/{run.JobId}");
            Assert.Equal((expected, "Failed"), (job.GetProperty("errorCode").GetString(), job.GetProperty("extractionOutcome").GetString()));
            var draft = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            Assert.Equal(("Failed", "Failed", expected), (draft.GetProperty("status").GetString(),
                draft.GetProperty("extractionOutcome").GetString(), draft.GetProperty("extractionErrorCode").GetString()));
            Assert.Equal(run.JobId, draft.GetProperty("extractionJobId").GetGuid());
            // The failed segment stays inspectable; no review row is written (it would shadow a previous good extraction).
            Assert.Contains(failure, draft.GetProperty("extractionFailure").GetProperty("segmentErrors").EnumerateArray().Select(item => item.GetString()));
            using var noReview = await client.GetAsync(ReviewUrl(run));
            Assert.Equal(HttpStatusCode.NotFound, noReview.StatusCode);
            Assert.False(await db.ReceiptDraftExtractions.AnyAsync(row => row.DraftId == run.DraftId));
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [Fact]
    public void When_segments_fail_differently_the_most_actionable_cause_wins()
    {
        Assert.Equal(ProcessingError.NoCompliantEndpoint, ExtractionFailureCause.From(["Unavailable", "MalformedOutput", "NoCompliantEndpoint"]));
        Assert.Equal(ProcessingError.ReasoningBudgetExhausted, ExtractionFailureCause.From(["Truncated", "ReasoningBudgetExhausted", "Unavailable"]));
        Assert.Equal(ProcessingError.ExtractionTruncated, ExtractionFailureCause.From(["MalformedOutput", "Truncated"]));
        Assert.Equal(ProcessingError.InvalidOutput, ExtractionFailureCause.From(["Unavailable", "InvalidSegmentReference"]));
        Assert.Equal(ProcessingError.ProviderFailure, ExtractionFailureCause.From(["NotProcessed", "RateLimited"]));
        // Our own conditions (budget cap, checkpoint, image) have no specific cause: the generic StageFailed stays.
        Assert.Null(ExtractionFailureCause.From(["BudgetExceeded", "NotProcessed", "DerivedImageUnavailable", "CheckpointMismatch"]));
    }

    [PostgresFact]
    public async Task A_partial_failure_stays_an_incomplete_review_with_the_coverage_gap_surfaced()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Charges[owner.WorkspaceId!.Value] = IReceiptExtractor.CallsPerSegment;
        fixtures.Set(owner.WorkspaceId.Value, (input, _) => Task.FromResult(input.Text.Contains("segmentId=p0-s0", StringComparison.Ordinal)
            ? Replay(SegmentLayout(input)) : AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
        try
        {
            var run = await StartPagesAsync(client, token, 1);
            await WaitAsync(owner, run, "Succeeded");
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(ReceiptDraftStatus.NeedsReview, await db.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            Assert.Equal(1, await db.ReceiptLineVersions.CountAsync(row => row.DraftId == run.DraftId));

            var draft = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            Assert.Equal(("NeedsReview", "Incomplete"), (draft.GetProperty("status").GetString(), draft.GetProperty("extractionOutcome").GetString()));
            Assert.Equal(JsonValueKind.Null, draft.GetProperty("extractionErrorCode").ValueKind);
            var review = await ReadReviewAsync(client, run);
            Assert.False(review.GetProperty("coverageComplete").GetBoolean());
            var warnings = review.GetProperty("review").GetProperty("warnings").EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Contains("IncompleteCoverage", warnings);
            Assert.Contains("Truncated", warnings);
            var summary = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.False(summary.GetProperty("canConfirmNormally").GetBoolean());
            Assert.Contains(summary.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "IncompleteCoverage");
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [PostgresFact]
    public async Task A_zero_line_draft_cannot_be_confirmed_even_with_the_coverage_attestation_until_a_line_exists()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            var summary = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.False(summary.GetProperty("canConfirmNormally").GetBoolean());
            Assert.False(summary.GetProperty("canConfirmWithException").GetBoolean());
            var gate = Assert.Single(summary.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "NoLinesExtracted");
            Assert.Equal("Required", gate.GetProperty("severity").GetString());

            var shown = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            using var attested = await SendDraftAsync(client, HttpMethod.Post, DraftUrl(run) + "/confirm",
                new { coverageAttestation = "I read the whole receipt" }, token, shown.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, attested.StatusCode);
            using var problem = JsonDocument.Parse(await attested.Content.ReadAsStringAsync());
            Assert.Equal("confirmation_requires_review", problem.RootElement.GetProperty("code").GetString());
            Assert.Contains(problem.RootElement.GetProperty("review").GetProperty("issues").EnumerateArray(),
                issue => issue.GetProperty("code").GetString() == "NoLinesExtracted");

            // The owner enters a line by hand: the draft leaves Failed and the gate is gone.
            using var edited = await SendDraftAsync(client, HttpMethod.Patch, DraftUrl(run), new
            {
                lines = new[] { new { lineIdentityId = (Guid?)null, description = "Manual line", kind = "Product", lineAmount = "1.00" } }
            }, token, shown.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            var after = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.DoesNotContain(after.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "NoLinesExtracted");
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [PostgresFact]
    public async Task A_failed_extraction_never_overwrites_values_the_draft_already_holds()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, async (_, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return AiProviderResult.Failed(new AiFailure(AiFailureCode.ReasoningBudgetExhausted));
        });
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            // Values the draft already holds when the job ends (a replaced upload keeps the owner's header and lines).
            var identity = Guid.NewGuid();
            var fragment = Guid.NewGuid();
            var workspace = owner.WorkspaceId!.Value;
            db.ReceiptLineIdentities.Add(new ReceiptLineIdentity
                { Id = identity, WorkspaceId = owner.WorkspaceId!.Value, ReceiptId = run.ReceiptId, CreatedAt = DateTimeOffset.UtcNow });
            db.RawPrintedFragments.Add(new RawPrintedFragment
            {
                Id = fragment, WorkspaceId = workspace, ReceiptId = run.ReceiptId, SnapshotId = run.DraftId, Origin = FragmentOrigin.Manual,
                Sequence = 0, RawText = "Owner typed line", Kind = FragmentKind.Product
            });
            db.ReceiptLineVersions.Add(new ReceiptLineVersion
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = run.ReceiptId, SnapshotId = run.DraftId,
                LineIdentityId = identity, Sequence = 0, RawText = "Owner typed line", ManualDescription = "Owner typed line",
                ManualSourceFragmentId = fragment, ManualLineAmount = 1.50m, Kind = ReceiptLineKind.Product
            });
            await db.SaveChangesAsync();
            await db.ReceiptDrafts.Where(row => row.Id == run.DraftId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.MerchantName, "OWNER SHOP"));
            release.TrySetResult();
            await WaitAsync(owner, run, "Failed");

            db.ChangeTracker.Clear();
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(row => row.Id == run.DraftId);
            Assert.Equal((ReceiptDraftStatus.Failed, "OWNER SHOP"), (draft.Status, draft.MerchantName));
            var line = await db.ReceiptLineVersions.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            Assert.Equal((identity, "Owner typed line", 1.50m), (line.LineIdentityId, line.ManualDescription, line.ManualLineAmount));
            Assert.Equal(1, await db.RawPrintedFragments.CountAsync(row => row.DraftId == run.DraftId));
            // The owner's line means the gate does not apply: the draft is simply failed and editable.
            var summary = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run) + "/review");
            Assert.DoesNotContain(summary.GetProperty("issues").EnumerateArray(), issue => issue.GetProperty("code").GetString() == "NoLinesExtracted");
        }
        finally
        {
            release.TrySetResult();
            fixtures.Remove(owner.WorkspaceId!.Value);
        }
    }

    [PostgresFact]
    public async Task Reprocess_preview_shows_the_configuration_that_would_be_pinned_and_whether_it_equals_the_failed_attempt()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            var url = $"/api/v1/receipts/{run.ReceiptId}/reprocess-preview";
            var preview = await client.GetFromJsonAsync<JsonElement>(url);
            Assert.True(preview.GetProperty("available").GetBoolean());
            Assert.Equal(run.ReceiptId, preview.GetProperty("receiptId").GetGuid());
            var specialists = preview.GetProperty("specialists").EnumerateArray().ToDictionary(item => item.GetProperty("specialist").GetString()!);
            Assert.Contains("ReceiptTranscriber", specialists.Keys);
            Assert.Contains("ReceiptExtractor", specialists.Keys);
            Assert.Equal("Extraction", specialists["ReceiptExtractor"].GetProperty("phase").GetString());
            Assert.Equal("Fake", specialists["ReceiptExtractor"].GetProperty("provider").GetString());
            Assert.False(string.IsNullOrEmpty(specialists["ReceiptExtractor"].GetProperty("model").GetString()));
            Assert.False(string.IsNullOrEmpty(specialists["ReceiptExtractor"].GetProperty("contractVersion").GetString()));
            // Legacy pin: no reasoning setting and no generation budget recorded.
            Assert.Equal(JsonValueKind.Null, specialists["ReceiptExtractor"].GetProperty("reasoning").ValueKind);
            Assert.Equal(JsonValueKind.Null, specialists["ReceiptExtractor"].GetProperty("maxOutputTokens").ValueKind);
            var failed = preview.GetProperty("lastFailedJob");
            Assert.Equal((run.JobId, "ExtractionTruncated"), (failed.GetProperty("jobId").GetGuid(), failed.GetProperty("errorCode").GetString()));
            Assert.True(preview.GetProperty("sameAsLastFailed").GetBoolean());

            // A job pinned with another configuration is not "the same attempt".
            await using var scope = Scoped(owner);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await db.ProcessingJobs.Where(row => row.Id == run.JobId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConfigurationVersion, "m1-stub-v1"));
            Assert.False((await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("sameAsLastFailed").GetBoolean());

            // Only the latest attempt counts, and only for a configuration-related cause.
            await db.ProcessingJobs.Where(row => row.Id == run.JobId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConfigurationVersion, "ai-fake-default-v1")
                    .SetProperty(row => row.LastError, ProcessingError.DeadlineExpired));
            Assert.False((await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("sameAsLastFailed").GetBoolean());
            await db.ProcessingJobs.Where(row => row.Id == run.JobId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastError, ProcessingError.ExtractionTruncated));
            Assert.True((await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("sameAsLastFailed").GetBoolean());
            // A later extraction that succeeded: the earlier failure stays informative but is no longer "the last attempt".
            var failedJob = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Id = Guid.NewGuid(), WorkspaceId = failedJob.WorkspaceId, ReceiptId = failedJob.ReceiptId, DraftId = failedJob.DraftId,
                DraftVersion = failedJob.DraftVersion + 10, RequestedByUserId = failedJob.RequestedByUserId,
                ConfigurationVersion = failedJob.ConfigurationVersion, Status = ProcessingJobStatus.Succeeded,
                CreatedAt = failedJob.CreatedAt.AddMinutes(1), UpdatedAt = failedJob.CreatedAt.AddMinutes(1)
            });
            await db.SaveChangesAsync();
            var afterSuccess = await client.GetFromJsonAsync<JsonElement>(url);
            Assert.False(afterSuccess.GetProperty("sameAsLastFailed").GetBoolean());
            Assert.Equal(run.JobId, afterSuccess.GetProperty("lastFailedJob").GetProperty("jobId").GetGuid());

            // Read-only: no draft or job was created, and the receipt keeps its working draft.
            Assert.Equal(2, await db.ProcessingJobs.CountAsync(row => row.ReceiptId == run.ReceiptId));
            Assert.Equal(1, await db.ReceiptDrafts.CountAsync(row => row.ReceiptId == run.ReceiptId));
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [PostgresFact]
    public async Task Reprocess_preview_is_scoped_to_the_workspace_and_requires_a_session()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            var url = $"/api/v1/receipts/{run.ReceiptId}/reprocess-preview";
            using var foreign = factory.CreateBrowser();
            await IdentityHttpTests.LoginAsync(foreign, await CreateOwnerAsync());
            using var concealed = await foreign.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, concealed.StatusCode);
            using var anonymous = factory.CreateBrowser();
            using var denied = await anonymous.GetAsync(url);
            Assert.True(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Found, denied.StatusCode.ToString());
            using var unknown = await client.GetAsync($"/api/v1/receipts/{Guid.NewGuid()}/reprocess-preview");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }

    [PostgresFact]
    public async Task A_failed_new_extraction_leaves_the_previous_good_one_effective_and_extraction_required_holds_on_a_failed_draft()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var workspace = owner.WorkspaceId!.Value;
        fixtures.Set(workspace, (_, _) => Task.FromResult(Replay(CompactLayout())));
        try
        {
            var run = await StartAsync(client, token, Jpeg(220, 170));
            await WaitAsync(owner, run, "Succeeded");
            var good = await ReadReviewAsync(client, run);
            Assert.Equal(run.JobId, good.GetProperty("jobId").GetGuid());

            // A second extraction of the same draft (what a replacing upload starts) fails: nothing was read.
            fixtures.Set(workspace, (_, _) => Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
            Guid second;
            await using (var scope = Scoped(owner))
            {
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var draft = await db.ReceiptDrafts.SingleAsync(row => row.Id == run.DraftId);
                draft.Status = ReceiptDraftStatus.Processing;
                draft.Version++;
                var queue = scope.ServiceProvider.GetRequiredService<ReceiptProcessingQueue>();
                second = queue.Add(draft, owner.Id);
                await db.SaveChangesAsync();
                await queue.DispatchAfterCommitAsync(second);
            }
            await WaitAsync(owner, run with { JobId = second }, "Failed");

            await using var check = Scoped(owner);
            var verify = check.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(ReceiptDraftStatus.Failed, await verify.ReceiptDrafts.Where(row => row.Id == run.DraftId).Select(row => row.Status).SingleAsync());
            // The diagnostics of the failure are not an applied extraction: the good one stays the effective one everywhere.
            Assert.Equal(1, await verify.ReceiptDraftExtractions.CountAsync(row => row.DraftId == run.DraftId));
            var after = await ReadReviewAsync(client, run);
            Assert.Equal(run.JobId, after.GetProperty("jobId").GetGuid());
            Assert.True(after.GetProperty("fragments").GetArrayLength() > 0);
            var shown = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            Assert.Equal(("Failed", "ExtractionTruncated"), (shown.GetProperty("extractionOutcome").GetString(), shown.GetProperty("extractionErrorCode").GetString()));
            using var recompute = await SendDraftAsync(client, HttpMethod.Post, DraftUrl(run) + "/resolution/recompute", new { },
                token, shown.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.Accepted, recompute.StatusCode);
            Assert.Equal(1, await verify.ReceiptDraftExtractions.CountAsync(row => row.DraftId == run.DraftId));
        }
        finally { fixtures.Remove(workspace); }
    }

    [PostgresFact]
    public async Task Recompute_on_a_failed_draft_with_nothing_read_is_refused_as_extraction_required()
    {
        var owner = await CreateOwnerAsync();
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(owner.WorkspaceId!.Value, (_, _) => Task.FromResult(AiProviderResult.Failed(new AiFailure(AiFailureCode.Truncated))));
        try
        {
            var run = await StartAsync(client, token, Jpeg(100, 100));
            await WaitAsync(owner, run, "Failed");
            var shown = await client.GetFromJsonAsync<JsonElement>(DraftUrl(run));
            using var recompute = await SendDraftAsync(client, HttpMethod.Post, DraftUrl(run) + "/resolution/recompute", new { },
                token, shown.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.Conflict, recompute.StatusCode);
            using var problem = JsonDocument.Parse(await recompute.Content.ReadAsStringAsync());
            Assert.Equal("extraction_required", problem.RootElement.GetProperty("code").GetString());
        }
        finally { fixtures.Remove(owner.WorkspaceId!.Value); }
    }
}
