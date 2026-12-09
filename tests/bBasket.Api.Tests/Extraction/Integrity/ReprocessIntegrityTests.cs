using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Api.Tests.Imaging;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// End to end on the test host (upload, Quartz worker, real stage, mapper, persistence, publication, price sources) with the fixture
/// transcriber, no AI call: the economic result of a receipt read twice. The synthetic long tilted photo is planned in two segments;
/// the fixture reads three printed lines: ITEM A only in s0, ITEM OVERLAP in the overlap band read by BOTH segments (same text, same
/// physical place), ITEM B only in s1. Truth: 3 lines, 1,00 + 2,50 + 3,00 = 6,50. A double count shows as a fourth line or a sum
/// above 6,50; a silent loss as fewer lines without a mismatch flag and an incomplete coverage.
/// <list type="bullet">
/// <item>Retry (promoted from RetrySettingChangeProbe, review 2026-12-08): one job, the first read of s1 fails transiently; between
/// the two attempts the normalization switch flips (in the live singleton the worker uses) or the pinned page disappears.</item>
/// <item>Reprocess: the same receipt through TWO jobs with different normalization settings, each draft published.</item>
/// </list>
/// The normalization switch is a process-wide singleton: these tests stay in the serial web-host collection and restore it.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class ReprocessIntegrityTests(IdentityDatabase factory)
{
    private const decimal Truth = 6.50m;
    private static readonly string[] TruthLines = ["ITEM A 1,00=1.00", "ITEM OVERLAP 2,50=2.50", "ITEM B 3,00=3.00"];
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerOptions.Web) { Converters = { new WireBox() } };

    /// <summary>
    /// Retry with the switch unchanged (pinned normalized page), and with the pinned page lost between the attempts (geometry row
    /// deleted, normalized object deleted). Run concurrently, each in its own workspace, to share the 10 s retry wait.
    /// </summary>
    [PostgresFact]
    public async Task Retry_on_the_pinned_page_or_with_the_pin_lost_counts_each_line_at_most_once_and_flags_a_loss()
    {
        var runs = await Task.WhenAll(RetryAsync("normalized-retry"), RetryAsync("normalized-geometry-row-lost"),
            RetryAsync("normalized-object-lost"));
        var plain = runs[0];
        plain.AssertSucceeded(attempts: 2, normalizedPin: true);
        plain.AssertExactly(TruthLines);
        plain.AssertNoFlag();

        var geometryLost = runs[1];
        geometryLost.AssertSucceeded(attempts: 2, normalizedPin: true);
        // s0 (checkpointed on the normalized page) cannot be re-mapped and is not re-read: its own line is lost, but flagged.
        geometryLost.AssertExactly(["ITEM OVERLAP 2,50=2.50", "ITEM B 3,00=3.00"]);
        geometryLost.AssertFlagged("CheckpointMismatch");

        var objectLost = runs[2];
        objectLost.AssertSucceeded(attempts: 2, normalizedPin: true);
        objectLost.AssertExactly(["ITEM A 1,00=1.00", "ITEM OVERLAP 2,50=2.50"]);
        objectLost.AssertFlagged("DerivedImageUnavailable");
    }

    /// <summary>The switch flips between the two attempts of the same job: the job keeps the page it pinned, each line once.</summary>
    [PostgresTheory]
    [InlineData("normalized-then-switch-off")]
    [InlineData("switch-off-then-on")]
    public async Task Retry_after_the_normalization_switch_changed_keeps_the_pinned_page_and_counts_each_line_once(string scenario)
    {
        var run = await RetryAsync(scenario);
        run.AssertSucceeded(attempts: 2, normalizedPin: scenario == "normalized-then-switch-off");
        run.AssertExactly(TruthLines);
        run.AssertNoFlag();
    }

    /// <summary>
    /// The same receipt read by two distinct jobs with different normalization settings (upload with the first setting, publication,
    /// reprocess with the other setting, publication): each draft and revision holds each printed line once, each revision reconciles
    /// on 6,50, the first revision's price sources are withdrawn when the second is published (one live source per line, never two).
    /// </summary>
    [PostgresTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Reprocess_with_the_other_normalization_setting_publishes_each_line_once(bool firstNormalized, bool secondNormalized)
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var options = factory.Services.GetRequiredService<ReceiptNormalizationOptions>();
        var original = options.Enabled;
        fixtures.Set(workspace, (input, _) => Task.FromResult(Read(input)));
        try
        {
            SetEnabled(options, firstNormalized);
            var first = await StartAsync(client, token, Photo(firstNormalized ? 41 : 42));
            var job1 = await JobAsync(workspace, first.JobId, attempts: 1, normalizedPin: firstNormalized);
            await AssertDraftAsync(workspace, first.DraftId, job1);
            var revision1 = await ConfirmAsync(client, token, first.ReceiptId, first.DraftId, basePublished: null);

            SetEnabled(options, secondNormalized);
            using var reprocess = await SendAsync(client, $"/api/v1/receipts/{first.ReceiptId}/reprocess", new { reason = "Integrity reprocess" },
                token, revision1.ReceiptVersion);
            Assert.Equal(HttpStatusCode.Accepted, reprocess.StatusCode);
            var next = await reprocess.Content.ReadFromJsonAsync<JsonElement>();
            var draft2 = next.GetProperty("draftId").GetGuid();
            var job2 = await JobAsync(workspace, next.GetProperty("jobId").GetGuid(), attempts: 1, normalizedPin: secondNormalized);
            Assert.NotEqual(first.DraftId, draft2);
            Assert.Equal(revision1.RevisionId, next.GetProperty("publishedRevisionId").GetGuid());
            await AssertDraftAsync(workspace, draft2, job2);
            var revision2 = await ConfirmAsync(client, token, first.ReceiptId, draft2, basePublished: revision1.RevisionId);

            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            // Each job wrote its own checkpoints, read the two segments once, and nothing of job 1 leaked into the draft of job 2.
            foreach (var job in new[] { job1, job2 })
                Assert.Equal(2, await db.ReceiptExtractionSegments.CountAsync(row => row.JobId == job.Id && row.ParsedJson != null));
            Assert.Equal(first.DraftId, (await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == job1.Id)).DraftId);
            Assert.Equal(draft2, (await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == job2.Id)).DraftId);

            // Both revisions: 3 lines, reconciled on 6,50. The receipt points at the second one.
            foreach (var revision in new[] { revision1.RevisionId, revision2.RevisionId })
            {
                var view = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{first.ReceiptId}/revisions/{revision}");
                Assert.Equal("6.50", view.GetProperty("computedDue").GetString());
                Assert.Equal(3, view.GetProperty("lines").GetArrayLength());
                var published = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.RevisionId == revision).ToArrayAsync();
                Assert.Equal(TruthLines.Order(), published.Select(row => Show(row)).Order());
            }
            var receipt = await db.Receipts.AsNoTracking().SingleAsync(row => row.Id == first.ReceiptId);
            Assert.Equal(revision2.RevisionId, receipt.PublishedRevisionId);
            Assert.Null(receipt.WorkingDraftId);

            // Price sources: the first revision's are all withdrawn, the second revision has one live source per line, never two.
            var sources = await db.PriceObservationSources.AsNoTracking().Where(row => row.ReceiptId == first.ReceiptId).ToArrayAsync();
            var old = sources.Where(row => row.RevisionId == revision1.RevisionId).ToArray();
            Assert.Equal(3, old.Length);
            Assert.All(old, row => Assert.Equal(PriceSourceStatus.Withdrawn, row.Status));
            var live = sources.Where(row => row.Status != PriceSourceStatus.Withdrawn).ToArray();
            Assert.Equal(3, live.Length);
            Assert.All(live, row => Assert.Equal(revision2.RevisionId, row.RevisionId));
            Assert.Equal(3, live.Select(row => row.LineVersionId).Distinct().Count());
            Assert.Equal(3, live.Select(row => row.LineIdentityId).Distinct().Count());
            var observations = live.Where(row => row.ObservationId.HasValue).Select(row => row.ObservationId!.Value).ToArray();
            Assert.Equal(observations.Length, observations.Distinct().Count());
            Assert.Equal(sources.Length, old.Length + live.Length);
        }
        finally
        {
            SetEnabled(options, original);
            fixtures.Remove(workspace);
        }
    }

    // ---- the fixture transcriber ----

    /// <summary>
    /// The interpreted read of one segment: segment-relative boxes of the printed lines; the overlap line sits 64 px above the end of
    /// s0 (inside the 128 px overlap) and is read by both segments. Merchant and date are printed at the top (s0), the total at the
    /// bottom (s1), so a complete read is confirmable.
    /// </summary>
    private static AiProviderResult Read(AiInput input)
    {
        var segment = Segment(input);
        using var crop = SKBitmap.Decode(input.Images[0].Bytes.ToArray());
        var height = crop.Height;
        var fragments = new List<AiReceiptWireFragment>();
        var lines = new List<AiReceiptWireLine>();
        string Fragment(string text, decimal top)
        {
            var id = $"f{fragments.Count}";
            fragments.Add(new AiReceiptWireFragment(id, 0, segment, fragments.Count, text, new AiBoundingBox(0.1m, top / height, 0.7m, 40m / height)));
            return id;
        }
        void Line(string text, string amount, decimal top)
            => lines.Add(new AiReceiptWireLine(lines.Count + 1, text, "Product", null, "Unknown", null, null, "Unknown", amount, null, null, 0,
                [Fragment(text, top)]));
        AiReceiptWireMerchant merchant;
        AiReceiptWireDocument document;
        if (segment == "p0-s0")
        {
            var name = Fragment("BOTTEGA LUNARIA", 60);
            var date = Fragment("21-11-26 S01", 120);
            Line("ITEM A 1,00", "1.00", 200);
            Line("ITEM OVERLAP 2,50", "2.50", height - 64 - 20);
            merchant = new AiReceiptWireMerchant("BOTTEGA LUNARIA", null, null, null, null, [name]);
            document = new AiReceiptWireDocument("2026-11-21", null, null, "S01", "EUR", null, null, new(date, null, date));
        }
        else
        {
            Line("ITEM OVERLAP 2,50", "2.50", 64 - 20);
            Line("ITEM B 3,00", "3.00", Math.Min(height - 160, 400));
            var total = Fragment("TOTALE 6,50 €", Math.Min(height - 80, 480));
            merchant = new AiReceiptWireMerchant(null, null, null, null, null, []);
            document = new AiReceiptWireDocument(null, null, null, null, "EUR", "6.50", null, new(null, total));
        }
        var wire = new AiReceiptWireExtraction(merchant, document, new AiReceiptCoverage([0], false), fragments, lines, [], [], []);
        return new AiProviderResult(JsonSerializer.Serialize(wire, WireJson), null);
    }

    private static string Show(ReceiptLineVersion row)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{row.RawText}={row.PrintedAmount:0.00}");

    /// <summary>The review's warnings and anomaly codes (the flags a loss must raise), without the evidence payload.</summary>
    private static string Flags(string reviewJson)
    {
        using var review = JsonDocument.Parse(reviewJson);
        var codes = new List<string>();
        if (review.RootElement.TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array)
            codes.AddRange(warnings.EnumerateArray().Select(item => item.GetString() ?? ""));
        if (review.RootElement.TryGetProperty("anomalies", out var anomalies) && anomalies.ValueKind == JsonValueKind.Array)
            codes.AddRange(anomalies.EnumerateArray().Select(item => item.TryGetProperty("code", out var code) ? code.GetString() ?? "" : ""));
        return string.Join(',', codes);
    }

    private static string Segment(AiInput input) => Regex.Match(input.Text, "segmentId=(p[0-9]+-s[0-9]+)").Groups[1].Value;

    private static byte[] Photo(int seed)
    {
        using var scene = SyntheticReceiptPhoto.Render(800, 2400, [(180, -50), (560, -15), (535, 2450), (215, 2425)],
            SyntheticReceiptPhoto.Wood, seed: seed);
        using var encoded = scene.Bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded.ToArray();
    }

    // ---- retry runs ----

    private sealed record RetryRun(string Scenario, ProcessingJobStatus Status, int Attempt, bool NormalizedPin, string[] Lines,
        decimal Counted, bool CoverageComplete, string Review, string[] SegmentErrors)
    {
        private string Describe() => $"{Scenario}: status {Status} attempt {Attempt} normalizedPin {NormalizedPin} lines [{string.Join("; ", Lines)}] " +
            $"counted {Counted} coverage {(CoverageComplete ? "complete" : "incomplete")} segmentErrors [{string.Join(',', SegmentErrors)}] flags [{Review}]";

        public void AssertSucceeded(int attempts, bool normalizedPin)
        {
            Assert.True(Status == ProcessingJobStatus.Succeeded && Attempt == attempts, Describe());
            Assert.True(NormalizedPin == normalizedPin, "Pinned page space: " + Describe());
        }

        /// <summary>Exactly these lines (text=amount), each once; the counted components equal their sum, never above the truth.</summary>
        public void AssertExactly(string[] expected)
        {
            Assert.True(Lines.Length == Lines.Distinct().Count(), "A printed line on two draft lines (double count): " + Describe());
            Assert.True(Lines.Order().SequenceEqual(expected.Order()), "Lines: " + Describe());
            var sum = expected.Sum(line => decimal.Parse(line.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture));
            Assert.True(Counted == sum && Counted <= Truth, "Counted amount: " + Describe());
        }

        public void AssertNoFlag()
        {
            Assert.True(CoverageComplete && SegmentErrors.Length == 0, "A complete read: " + Describe());
            Assert.DoesNotContain("CheckpointMismatch", Review, StringComparison.Ordinal);
            Assert.DoesNotContain("DerivedImageUnavailable", Review, StringComparison.Ordinal);
        }

        /// <summary>A line lost because the pinned page disappeared is never silent: flagged and the coverage incomplete.</summary>
        public void AssertFlagged(string code)
        {
            Assert.False(CoverageComplete, "A lost line leaves the coverage incomplete: " + Describe());
            Assert.True(SegmentErrors.Contains(code) || Review.Contains(code, StringComparison.Ordinal), $"Flag {code}: " + Describe());
        }
    }

    /// <summary>One photo per scenario (distinct derivative hashes: the concurrent runs never share a page geometry row).</summary>
    private static readonly Dictionary<string, int> Seeds = new()
    {
        ["normalized-retry"] = 31, ["normalized-then-switch-off"] = 32, ["switch-off-then-on"] = 33,
        ["normalized-geometry-row-lost"] = 34, ["normalized-object-lost"] = 35
    };

    private async Task<RetryRun> RetryAsync(string scenario)
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var options = factory.Services.GetRequiredService<ReceiptNormalizationOptions>();
        var original = options.Enabled;
        var calls = new ConcurrentDictionary<string, int>();
        fixtures.Set(workspace, async (input, _) =>
        {
            var segment = Segment(input);
            if (segment == "p0-s1" && calls.AddOrUpdate(segment, 1, (_, previous) => previous + 1) == 1)
            {
                // Between attempt 1 and attempt 2.
                switch (scenario)
                {
                    case "normalized-then-switch-off": SetEnabled(options, false); break;
                    case "switch-off-then-on": SetEnabled(options, true); break;
                    case "normalized-geometry-row-lost":
                    case "normalized-object-lost":
                        await using (var scope = Scoped(workspace))
                        {
                            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                            var image = await db.ReceiptImages.AsNoTracking().SingleAsync(row => row.WorkspaceId == workspace);
                            var hash = image.Data.DerivedSha256;
                            if (scenario == "normalized-geometry-row-lost")
                                await db.ReceiptPageGeometries.Where(row => row.DerivedSha256 == hash).ExecuteDeleteAsync();
                            else
                            {
                                var record = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == hash);
                                scope.ServiceProvider.GetRequiredService<IObjectStorage>()
                                    .Delete(new StoredObject(workspace, record.NormalizedKey!.Value, false));
                            }
                        }
                        break;
                }
                return AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Transient: true));
            }
            return Read(input);
        });
        if (scenario == "switch-off-then-on") SetEnabled(options, false);
        try
        {
            var run = await StartAsync(client, token, Photo(Seeds[scenario]));
            var status = await WaitAsync(workspace, run.JobId);
            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.SnapshotId == run.DraftId).ToArrayAsync();
            var counted = await db.EconomicComponents.AsNoTracking()
                .Where(row => row.SnapshotId == run.DraftId && row.Inclusion == EconomicInclusion.Counted).SumAsync(row => row.SignedAmount ?? 0);
            var extraction = await db.ReceiptDraftExtractions.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            var errors = await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == run.JobId)
                .Select(row => row.ParsedJson).ToArrayAsync();
            var segmentErrors = errors.Where(json => json != null)
                .Select(json => JsonSerializer.Deserialize<ReceiptSegmentObservation>(json!, JsonSerializerOptions.Web)!.Error)
                .Where(error => error is not null).Select(error => error!).ToArray();
            return new RetryRun(scenario, status, job.Attempt, NormalizedPin(job.PageSpaceJson),
                [.. lines.Select(Show)], counted, extraction.CoverageComplete, Flags(extraction.ReviewJson),
                segmentErrors);
        }
        finally
        {
            if (scenario is "normalized-then-switch-off" or "switch-off-then-on") SetEnabled(options, original);
            fixtures.Remove(workspace);
        }
    }

    // ---- host helpers ----

    private static bool NormalizedPin(string? pageSpaceJson)
    {
        Assert.False(string.IsNullOrEmpty(pageSpaceJson), "The job pins its page space at the first attempt.");
        using var pin = JsonDocument.Parse(pageSpaceJson!);
        var page = Assert.Single(pin.RootElement.EnumerateArray());
        return page.TryGetProperty("normalizedSha256", out var normalized) && normalized.ValueKind == JsonValueKind.String;
    }

    private static void SetEnabled(ReceiptNormalizationOptions options, bool value)
        => typeof(ReceiptNormalizationOptions).GetField("<Enabled>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(options, value);

    private async Task<ProcessingJob> JobAsync(Guid workspace, Guid jobId, int attempts, bool normalizedPin)
    {
        Assert.Equal(ProcessingJobStatus.Succeeded, await WaitAsync(workspace, jobId));
        await using var scope = Scoped(workspace);
        var job = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == jobId);
        Assert.Equal(attempts, job.Attempt);
        Assert.Equal(normalizedPin, NormalizedPin(job.PageSpaceJson));
        return job;
    }

    /// <summary>The draft of one job: each printed line once with its amount, counted 6,50, complete coverage.</summary>
    private async Task AssertDraftAsync(Guid workspace, Guid draftId, ProcessingJob job)
    {
        await using var scope = Scoped(workspace);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.SnapshotId == draftId).ToArrayAsync();
        Assert.Equal(TruthLines.Order(), lines.Select(row => Show(row)).Order());
        var counted = await db.EconomicComponents.AsNoTracking()
            .Where(row => row.SnapshotId == draftId && row.Inclusion == EconomicInclusion.Counted).SumAsync(row => row.SignedAmount ?? 0);
        Assert.Equal(Truth, counted);
        var extraction = await db.ReceiptDraftExtractions.AsNoTracking().SingleAsync(row => row.DraftId == draftId);
        Assert.True(extraction.CoverageComplete, $"Job {job.Id}: complete coverage expected, flags [{Flags(extraction.ReviewJson)}]");
    }

    private sealed record Published(Guid RevisionId, string ReceiptVersion);

    private static async Task<Published> ConfirmAsync(HttpClient client, string token, Guid receiptId, Guid draftId, Guid? basePublished)
    {
        var draftUrl = $"/api/v1/receipts/{receiptId}/drafts/{draftId}";
        using var review = await client.GetAsync(draftUrl + "/review");
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        var body = await review.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("canConfirmNormally").GetBoolean(), "Confirmable draft expected: " + body);
        Assert.Equal("6.50", body.GetProperty("computedDue").GetString());
        var version = review.Headers.ETag!.Tag.Trim('"');
        using var confirmed = await SendAsync(client, draftUrl + "/confirm", new { basePublishedRevisionId = basePublished }, token, version);
        Assert.True(confirmed.StatusCode == HttpStatusCode.Created, await confirmed.Content.ReadAsStringAsync());
        var result = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        return new Published(result.GetProperty("revisionId").GetGuid(), confirmed.Headers.ETag!.Tag.Trim('"'));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object payload, string token, string version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private AsyncServiceScope Scoped(Guid workspace)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
        return scope;
    }

    private async Task<ProcessingJobStatus> WaitAsync(Guid workspace, Guid jobId)
    {
        await using var scope = Scoped(workspace);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (true)
        {
            var observed = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == jobId).Select(row => row.Status).SingleAsync(deadline.Token);
            if (observed is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled) return observed;
            await Task.Delay(75, deadline.Token);
        }
    }

    private static async Task<(Guid ReceiptId, Guid DraftId, Guid JobId)> StartAsync(HttpClient client, string token, byte[] image)
    {
        using var create = await ReceiptStorageTests.CreateAsync(client, token, Guid.NewGuid().ToString("N"));
        var location = create.Headers.Location!.OriginalString;
        using var put = await ReceiptStorageTests.PutAsync(client, location, image, token);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, location + "/complete")
        {
            Content = JsonContent.Create(new { mode = "Ai", pageHashes = new[] { Convert.ToHexStringLower(SHA256.HashData(image)) } })
        };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.Add("If-Match", "\"2\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (body.RootElement.GetProperty("receiptId").GetGuid(), body.RootElement.GetProperty("draftId").GetGuid(),
            body.RootElement.GetProperty("jobId").GetGuid());
    }

    /// <summary>Writes boxes the way a model emits them: bbox_2d integers on a 0..1000 grid.</summary>
    private sealed class WireBox : System.Text.Json.Serialization.JsonConverter<AiBoundingBox>
    {
        public override AiBoundingBox Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, AiBoundingBox value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var corner in new[] { value.X, value.Y, value.X + value.Width, value.Y + value.Height })
                writer.WriteNumberValue((int)Math.Round(corner * 1000m, MidpointRounding.AwayFromZero));
            writer.WriteEndArray();
        }
    }
}
