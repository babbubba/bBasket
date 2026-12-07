using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Storage;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// G4 end to end with a fixture transcriber (no AI call): upload of a synthetic tilted photo, page geometry before tiling,
/// normalized derivative stored aside, evidence persisted in the space of the current derivative, contract C view and its
/// authorized endpoint, rollback switch, and the storage sweep. Originals and current derivatives are never written.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptNormalizationFlowTests(IdentityDatabase factory)
{
    /// <summary>The box every fixture fragment reports, on the 0..1000 grid of the wire format (exact in decimals).</summary>
    private static readonly AiBoundingBox FixtureBox = new(0.100m, 0.400m, 0.500m, 0.030m);

    [PostgresFact]
    public async Task Tilted_photo_is_transcribed_normalized_and_evidence_is_stored_in_derivative_space()
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        using var foreign = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(foreign, await factory.NewOwnerAsync());

        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var tiles = new List<(int Width, int Height)>();
        fixtures.Set(workspace, (input, _) =>
        {
            using (var tile = SKBitmap.Decode(input.Images[0].Bytes.ToArray()))
                lock (tiles) tiles.Add((tile.Width, tile.Height));
            return Task.FromResult(Replay(SegmentLayout(input)));
        });
        byte[] photo;
        using (var scene = ReceiptGeometryAnalyzerTests.TiltedLongReceipt())
        using (var encoded = scene.Bitmap.Encode(SKEncodedImageFormat.Jpeg, 92))
            photo = encoded.ToArray();
        try
        {
            var run = await StartAsync(client, token, photo);
            await WaitAsync(workspace, run.JobId);

            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
            var image = await db.ReceiptImages.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            var data = image.Data;

            // Original and current derivative unchanged: stored bytes still match the upload and the recorded hashes.
            Assert.Equal(Hash(photo), data.Sha256);
            Assert.Equal(data.Sha256, Hash(await ReadAsync(storage, workspace, data.OriginalKey)));
            Assert.Equal(data.DerivedSha256, Hash(await ReadAsync(storage, workspace, data.DerivedKey)));

            // Geometry Applied, normalized derivative stored aside as its own object, checked by hash.
            var geometry = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == data.DerivedSha256);
            Assert.Equal((PageGeometryStatus.Applied, (string?)null, PageGeometry.CurrentVersion),
                (geometry.Status, geometry.Reason, geometry.GeometryVersion));
            Assert.Equal((data.DerivedWidth, data.DerivedHeight), (geometry.DerivativeWidth, geometry.DerivativeHeight));
            var normalizedKey = geometry.NormalizedKey!.Value;
            Assert.DoesNotContain(normalizedKey, new[] { data.OriginalKey, data.DerivedKey });
            var normalizedBytes = await ReadAsync(storage, workspace, normalizedKey);
            Assert.Equal(geometry.NormalizedSha256, Hash(normalizedBytes));
            using (var normalized = SKBitmap.Decode(normalizedBytes))
                Assert.Equal((geometry.NormalizedWidth, geometry.NormalizedHeight), (normalized.Width, normalized.Height));
            // G5: the physical rows of the stored normalized image, detected once (contract-A detector, rows-v1), unit coordinates.
            Assert.Equal(ReceiptRowDetector.Version, geometry.RowDetectorVersion);
            var rows = JsonSerializer.Deserialize<NormalizedPageRows>(geometry.RowsJson!, JsonSerializerOptions.Web)!;
            // jsonb reorders keys: compare the round-tripped model with a fresh detection on the stored normalized bytes.
            Assert.Equal(JsonSerializer.Serialize(NormalizedPageRows.Detect(normalizedBytes), JsonSerializerOptions.Web),
                JsonSerializer.Serialize(rows, JsonSerializerOptions.Web));
            Assert.True(rows.Rows.Count >= 60, $"{rows.Rows.Count} rows");
            Assert.All(rows.Rows.Where(row => row.Confidence > 0), row => Assert.InRange(row.AngleDegrees, -0.5, 0.5));

            // The transcriber saw the normalized page, never the current derivative.
            var planned = ReceiptExtractorStage.Plan(new TranscriptionPage(image, data with
            {
                DerivedWidth = geometry.NormalizedWidth!.Value, DerivedHeight = geometry.NormalizedHeight!.Value
            }, Homography.FromArray(geometry.ToDerivative!), geometry.GeometryVersion));
            Assert.Equal(planned.Count, tiles.Count);
            Assert.All(tiles, tile => Assert.Equal(geometry.NormalizedWidth, tile.Width));

            // Persisted evidence is in the space of the current derivative: band geometry, boxes mapped by the inverse homography.
            var toDerivative = Homography.FromArray(geometry.ToDerivative!);
            var segments = await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == run.JobId)
                .OrderBy(row => row.SegmentIndex).ToArrayAsync();
            Assert.Equal(planned.Count, segments.Length);
            foreach (var (row, normalizedSegment) in segments.Zip(planned))
            {
                var observation = JsonSerializer.Deserialize<ReceiptSegmentObservation>(row.ParsedJson, JsonSerializerOptions.Web)!;
                var band = NormalizedSegmentMapper.DerivativeBand(normalizedSegment, geometry.NormalizedWidth!.Value, data.DerivedWidth,
                    data.DerivedHeight, toDerivative);
                Assert.Equal(band, observation.Geometry);
                Assert.Equal(data.DerivedHeight, observation.Geometry.PageHeight);
                var fragment = Assert.Single(observation.Value!.Fragments);
                Assert.Equal(NormalizedSegmentMapper.ToBand(FixtureBox, normalizedSegment, geometry.NormalizedWidth!.Value, band,
                    data.DerivedWidth, toDerivative), fragment.Bbox);
                // Independent check: the stored box contains the derivative position of the centre of the box that was read.
                var (cx, cy) = toDerivative.Map(0.35 * geometry.NormalizedWidth!.Value,
                    normalizedSegment.Top + 0.415 * normalizedSegment.Height);
                var stored = fragment.Bbox!;
                Assert.InRange(cx / data.DerivedWidth, (double)stored.X, (double)(stored.X + stored.Width));
                Assert.InRange((cy - band.Top) / band.Height, (double)stored.Y, (double)(stored.Y + stored.Height));
                // GEO-G4b: the checkpoint keeps the exact box as read, on the whole normalized page, with the geometry version.
                Assert.Equal(NormalizedSegmentMapper.ToPage(FixtureBox, normalizedSegment), fragment.NormalizedBbox);
                Assert.Equal(PageGeometry.CurrentVersion, fragment.GeometryVersion);
            }

            // GEO-G4b: review.evidence[] carries normalizedBox (unit, normalized page) + geometryVersion beside the unchanged
            // originalBox; the exact box taken through toDerivative lies inside originalBox, its enclosing rectangle.
            var extraction = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}/extraction");
            var boxed = extraction.GetProperty("review").GetProperty("evidence").EnumerateArray()
                .Where(item => item.GetProperty("originalBox").ValueKind == JsonValueKind.Object).ToArray();
            Assert.Equal(planned.Count, boxed.Length);
            foreach (var item in boxed)
            {
                Assert.Equal(PageGeometry.CurrentVersion, item.GetProperty("geometryVersion").GetString());
                var exact = Box(item.GetProperty("normalizedBox"));
                var original = Box(item.GetProperty("originalBox"));
                var segmentIndex = item.GetProperty("segmentIndex").GetInt32();
                Assert.Equal(NormalizedSegmentMapper.ToPage(FixtureBox, planned[segmentIndex]), exact);
                foreach (var (u, v) in new[] { (exact.X, exact.Y), (exact.X + exact.Width, exact.Y), (exact.X + exact.Width,
                             exact.Y + exact.Height), (exact.X, exact.Y + exact.Height) })
                {
                    var (px, py) = toDerivative.Map((double)u * geometry.NormalizedWidth!.Value, (double)v * geometry.NormalizedHeight!.Value);
                    // EXIF origin 1 (synthetic JPEG): fractions of the original = fractions of the derivative.
                    Assert.InRange(px / data.DerivedWidth, (double)original.X - 1e-5, (double)(original.X + original.Width) + 1e-5);
                    Assert.InRange(py / data.DerivedHeight, (double)original.Y - 1e-5, (double)(original.Y + original.Height) + 1e-5);
                }
            }
            // Isolation unchanged: another workspace does not see the extraction review.
            using (var hidden = await foreign.GetAsync($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}/extraction"))
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

            // Contract C view on the draft: href and unit matrices consistent with the stored pixel homography.
            var view = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}");
            var pageView = Assert.Single(view.GetProperty("images").EnumerateArray());
            var normalizedView = pageView.GetProperty("normalized");
            var href = normalizedView.GetProperty("href").GetString()!;
            Assert.Equal($"/api/v1/receipt-images/{image.Id}/normalized", href);
            Assert.Equal(PageGeometry.CurrentVersion, normalizedView.GetProperty("geometryVersion").GetString());
            Assert.Equal(geometry.NormalizedWidth, normalizedView.GetProperty("width").GetInt32());
            Assert.Equal(geometry.NormalizedHeight, normalizedView.GetProperty("height").GetInt32());
            var unitTo = Homography.FromArray(normalizedView.GetProperty("toDerivative").EnumerateArray().Select(item => item.GetDouble()).ToArray());
            var unitFrom = Homography.FromArray(normalizedView.GetProperty("fromDerivative").EnumerateArray().Select(item => item.GetDouble()).ToArray());
            foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (0.5, 0.5), (0.2, 0.9), (1.0, 1.0) })
            {
                var (px, py) = toDerivative.Map(u * geometry.NormalizedWidth!.Value, v * geometry.NormalizedHeight!.Value);
                var (ux, uy) = unitTo.Map(u, v);
                Assert.True(Math.Abs(ux * data.DerivedWidth - px) < 0.01 && Math.Abs(uy * data.DerivedHeight - py) < 0.01);
                var (bu, bv) = unitFrom.Map(ux, uy);
                Assert.True(Math.Abs(bu - u) < 1e-6 && Math.Abs(bv - v) < 1e-6);
            }

            // Authorized endpoint: the owner gets the stored normalized bytes, another workspace gets 404, the original is unchanged.
            using (var served = await client.GetAsync(href))
            {
                Assert.Equal(HttpStatusCode.OK, served.StatusCode);
                Assert.Equal("image/jpeg", served.Content.Headers.ContentType?.MediaType);
                Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
                Assert.Equal(normalizedBytes, await served.Content.ReadAsByteArrayAsync());
            }
            using (var concealed = await foreign.GetAsync(href)) Assert.Equal(HttpStatusCode.NotFound, concealed.StatusCode);
            using (var original = await client.GetAsync($"/api/v1/receipt-images/{image.Id}"))
                Assert.Equal(photo, await original.Content.ReadAsByteArrayAsync());

            // One geometry row for the page, computed once per derivative content and geometry version.
            Assert.Equal(1, await db.ReceiptPageGeometries.CountAsync());

            // The sweep keeps the normalized derivative while its geometry references it.
            var directory = Path.Combine(factory.StorageRoot, workspace.ToString("N"));
            foreach (var file in Directory.EnumerateFiles(directory, "*.blob"))
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
            await using (var maintenance = factory.Services.CreateAsyncScope())
                await maintenance.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
            Assert.Equal(geometry.NormalizedSha256, Hash(await ReadAsync(storage, workspace, normalizedKey)));
            Assert.Equal(data.DerivedSha256, Hash(await ReadAsync(storage, workspace, data.DerivedKey)));

            // Rollback switch: with normalization disabled the view has no normalized page and the endpoint answers 404.
            await using var disabled = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddSingleton(new ReceiptNormalizationOptions(Enabled: false))));
            using var rollback = disabled.CreateClient(new() { BaseAddress = IdentityDatabase.Origin, AllowAutoRedirect = false });
            await IdentityHttpTests.LoginAsync(rollback, owner);
            var plain = await rollback.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}");
            Assert.False(HasNormalized(Assert.Single(plain.GetProperty("images").EnumerateArray())));
            using (var off = await rollback.GetAsync(href)) Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);

            // G4c (review L6): a corrupt geometry row (singular matrix) hides the normalized page of that image, never a 500.
            await db.ReceiptPageGeometries.Where(row => row.Id == geometry.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ToDerivative, new double[9]));
            using (var corrupt = await client.GetAsync($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}"))
            {
                Assert.Equal(HttpStatusCode.OK, corrupt.StatusCode);
                using var body = JsonDocument.Parse(await corrupt.Content.ReadAsStringAsync());
                Assert.False(HasNormalized(Assert.Single(body.RootElement.GetProperty("images").EnumerateArray())));
            }

            // G4c (review L5): the normalizer replaces an unusable Applied row, then one whose object is missing, with a fresh
            // analysis (same geometry, the object stored again), so the page and its view work again.
            var normalizer = scope.ServiceProvider.GetRequiredService<ReceiptPageNormalizer>();
            var repaired = await normalizer.ResolveAsync(workspace, image, default);
            Assert.True(repaired.Normalized);
            var replaced = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == data.DerivedSha256);
            Assert.NotEqual(geometry.Id, replaced.Id);
            Assert.Equal(geometry.ToDerivative, replaced.ToDerivative);
            Assert.Equal(replaced.NormalizedSha256, Hash(await ReadAsync(storage, workspace, replaced.NormalizedKey!.Value)));
            Assert.Equal(replaced.NormalizedSha256, Hash(repaired.SourceBytes!));
            storage.Delete(new StoredObject(workspace, replaced.NormalizedKey!.Value, Temporary: false));
            var restored = await normalizer.ResolveAsync(workspace, image, default);
            Assert.True(restored.Normalized);
            var again = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == data.DerivedSha256);
            Assert.NotEqual(replaced.Id, again.Id);
            Assert.Equal(again.NormalizedSha256, Hash(await ReadAsync(storage, workspace, again.NormalizedKey!.Value)));
            using (var shown = await client.GetAsync($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}"))
            {
                using var body = JsonDocument.Parse(await shown.Content.ReadAsStringAsync());
                Assert.True(HasNormalized(Assert.Single(body.RootElement.GetProperty("images").EnumerateArray())));
            }
            // The object of the first replaced row is no longer referenced: the sweep removes it, the current one stays.
            await using (var maintenance = factory.Services.CreateAsyncScope())
                await maintenance.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
            Assert.False(File.Exists(Path.Combine(directory, $"{normalizedKey:N}.blob")));
            Assert.Equal(again.NormalizedSha256, Hash(await ReadAsync(storage, workspace, again.NormalizedKey!.Value)));
            Assert.Equal(data.DerivedSha256, Hash(await ReadAsync(storage, workspace, data.DerivedKey)));
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    [PostgresFact]
    public async Task Page_that_cannot_be_normalized_keeps_the_current_derivative_with_a_recorded_reason()
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        fixtures.Set(workspace, (input, _) => Task.FromResult(Replay(SegmentLayout(input))));
        try
        {
            // A plain white page: nothing to detect, the analysis falls back with a reason.
            byte[] page;
            using (var bitmap = new SKBitmap(400, 900))
            {
                using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.White);
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
                page = encoded.ToArray();
            }
            var run = await StartAsync(client, token, page);
            await WaitAsync(workspace, run.JobId);

            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var image = await db.ReceiptImages.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            var geometry = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == image.Data.DerivedSha256);
            Assert.NotEqual(PageGeometryStatus.Applied, geometry.Status);
            Assert.False(string.IsNullOrEmpty(geometry.Reason));
            Assert.Null(geometry.NormalizedKey);
            Assert.Null(geometry.ToDerivative);
            Assert.Null(geometry.RowDetectorVersion);
            Assert.Null(geometry.RowsJson);

            // Segments planned and stored exactly as before G4: the geometry of the current derivative.
            var segment = Assert.Single(await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == run.JobId).ToArrayAsync());
            var observation = JsonSerializer.Deserialize<ReceiptSegmentObservation>(segment.ParsedJson, JsonSerializerOptions.Web)!;
            Assert.Equal(ReceiptExtractionTiles.Plan(image).Single(), observation.Geometry);
            Assert.Equal(FixtureBox, Assert.Single(observation.Value!.Fragments).Bbox);
            Assert.Null(observation.Value!.Fragments[0].NormalizedBbox);
            Assert.DoesNotContain("normalizedBbox", segment.ParsedJson, StringComparison.Ordinal);

            // GEO-G4b: nothing normalized on a page read as stored; originalBox as before.
            var extraction = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}/extraction");
            var evidence = extraction.GetProperty("review").GetProperty("evidence").EnumerateArray().ToArray();
            Assert.Contains(evidence, item => item.GetProperty("originalBox").ValueKind == JsonValueKind.Object);
            Assert.All(evidence, item =>
            {
                Assert.False(item.TryGetProperty("normalizedBox", out var box) && box.ValueKind != JsonValueKind.Null);
                Assert.False(item.TryGetProperty("geometryVersion", out var version) && version.ValueKind != JsonValueKind.Null);
            });

            var view = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}");
            Assert.False(HasNormalized(Assert.Single(view.GetProperty("images").EnumerateArray())));
            using var missing = await client.GetAsync($"/api/v1/receipt-images/{image.Id}/normalized");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            fixtures.Remove(workspace);
        }
    }

    /// <summary>A long tilted receipt whose derivative (800×2400) is planned in two segments, so a checkpoint exists before a retry.</summary>
    private static byte[] TwoSegmentPhoto(int seed)
    {
        using var scene = SyntheticReceiptPhoto.Render(800, 2400, [(180, -50), (560, -15), (535, 2450), (215, 2425)],
            SyntheticReceiptPhoto.Wood, seed: seed);
        using var encoded = scene.Bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded.ToArray();
    }

    /// <summary>The first read of segment p0-s1 fails transiently: segment 0 is checkpointed, the job retries.</summary>
    private static Func<AiInput, CancellationToken, Task<AiProviderResult>> TransientOnSecondSegment(ConcurrentDictionary<string, int> calls)
        => (input, _) =>
        {
            var segment = System.Text.RegularExpressions.Regex.Match(input.Text, "segmentId=(p[0-9]+-s[0-9]+)").Groups[1].Value;
            var count = calls.AddOrUpdate(segment, 1, (_, previous) => previous + 1);
            return Task.FromResult(segment == "p0-s1" && count == 1
                ? AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Transient: true))
                : Replay(SegmentLayout(input)));
        };

    /// <summary>
    /// G4c / M1: the normalizer fails on attempt 1 (the page is read on its derivative) and works on attempt 2. The page space was
    /// fixed with the first attempt, so attempt 2 keeps the derivative plan: the checkpoint of segment 0 is reused, nothing is
    /// lost or mismatched, and the page is not analysed again.
    /// </summary>
    [PostgresFact]
    public async Task Transient_normalizer_failure_keeps_the_job_on_the_derivative_across_attempts()
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var faults = factory.Services.GetRequiredService<GeometryFaults>();
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var calls = new ConcurrentDictionary<string, int>();
        fixtures.Set(workspace, TransientOnSecondSegment(calls));
        faults.Reset(800, 2400);
        faults.FailNext(800, 2400);
        try
        {
            var run = await StartAsync(client, token, TwoSegmentPhoto(seed: 11));
            await WaitAsync(workspace, run.JobId);

            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var image = await db.ReceiptImages.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal(2, job.Attempt);
            Assert.Equal([new PageSpacePin(0, image.Data.DerivedSha256)], PageSpacePin.Parse(job.PageSpaceJson!)!);
            var planned = ReceiptExtractionTiles.Plan(image);
            Assert.Equal(2, planned.Count);
            var observations = (await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == run.JobId)
                    .OrderBy(row => row.SegmentIndex).ToArrayAsync())
                .Select(row => JsonSerializer.Deserialize<ReceiptSegmentObservation>(row.ParsedJson, JsonSerializerOptions.Web)!).ToArray();
            Assert.Equal(planned, observations.Select(item => item.Geometry));
            Assert.All(observations, item => Assert.Null(item.Error));
            Assert.Equal((1, 2), (calls["p0-s0"], calls["p0-s1"]));
            // The failed analysis stored nothing, and the retry did not analyse the page again.
            Assert.Equal(1, faults.Calls(800, 2400));
            Assert.False(await db.ReceiptPageGeometries.AnyAsync(row => row.DerivedSha256 == image.Data.DerivedSha256));
            var extraction = await client.GetFromJsonAsync<JsonElement>($"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}/extraction");
            Assert.DoesNotContain("CheckpointMismatch", extraction.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            fixtures.Remove(workspace);
            faults.Reset(800, 2400);
        }
    }

    /// <summary>
    /// G4c / M1: attempt 1 reads the page normalized and checkpoints segment 0; attempt 2 keeps the pinned normalized plan even
    /// if the analyzer would now fail. Flipping Imaging:Normalization:Enabled off mid-job is safe: a disabled normalizer no longer
    /// picks the normalized page for a new job, but resolves the pinned page exactly as the checkpoints were planned.
    /// </summary>
    [PostgresFact]
    public async Task Pinned_normalized_page_survives_a_retry_and_a_disabled_switch()
    {
        var owner = await factory.NewOwnerAsync();
        var workspace = owner.WorkspaceId!.Value;
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        var faults = factory.Services.GetRequiredService<GeometryFaults>();
        var fixtures = factory.Services.GetRequiredService<ReceiptExtractionFixtures>();
        var calls = new ConcurrentDictionary<string, int>();
        fixtures.Set(workspace, (input, ct) =>
        {
            // From the transient failure on, any new analysis fails: the retry must not need one.
            if (input.Text.Contains("segmentId=p0-s1", StringComparison.Ordinal)) faults.FailNext(800, 2400, 100);
            return TransientOnSecondSegment(calls)(input, ct);
        });
        faults.Reset(800, 2400);
        try
        {
            var run = await StartAsync(client, token, TwoSegmentPhoto(seed: 12));
            await WaitAsync(workspace, run.JobId);

            await using var scope = Scoped(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
            var image = await db.ReceiptImages.AsNoTracking().SingleAsync(row => row.DraftId == run.DraftId);
            var geometry = await db.ReceiptPageGeometries.AsNoTracking().SingleAsync(row => row.DerivedSha256 == image.Data.DerivedSha256);
            Assert.Equal(PageGeometryStatus.Applied, geometry.Status);
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(row => row.Id == run.JobId);
            Assert.Equal(2, job.Attempt);
            var pin = Assert.Single(PageSpacePin.Parse(job.PageSpaceJson!)!);
            Assert.Equal(new PageSpacePin(0, image.Data.DerivedSha256, PageGeometry.CurrentVersion, geometry.NormalizedSha256), pin);

            var observations = (await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == run.JobId)
                    .OrderBy(row => row.SegmentIndex).ToArrayAsync())
                .Select(row => JsonSerializer.Deserialize<ReceiptSegmentObservation>(row.ParsedJson, JsonSerializerOptions.Web)!).ToArray();
            Assert.Equal(2, observations.Length);
            Assert.All(observations, item => Assert.Null(item.Error));
            Assert.All(observations, item => Assert.NotNull(Assert.Single(item.Value!.Fragments).NormalizedBbox));
            Assert.Equal((1, 2), (calls["p0-s0"], calls["p0-s1"]));
            Assert.Equal(1, faults.Calls(800, 2400));

            // Switch off mid-job: a new decision falls back to the derivative, the pinned page is planned as the checkpoints were.
            var disabled = new ReceiptPageNormalizer(db, storage, scope.ServiceProvider.GetRequiredService<IReceiptGeometryAnalyzer>(),
                new ReceiptNormalizationOptions(Enabled: false), TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ReceiptPageNormalizer>.Instance);
            Assert.False((await disabled.ResolveAsync(workspace, image, default)).Normalized);
            var page = await disabled.ResolvePinnedAsync(workspace, image, pin, default);
            Assert.True(page.Normalized);
            Assert.Equal(geometry.NormalizedSha256, page.Source.DerivedSha256);
            var planned = ReceiptExtractorStage.Plan(page);
            Assert.Equal(observations.Select(item => item.Geometry), planned.Select(segment => NormalizedSegmentMapper.DerivativeBand(
                segment, page.Source.DerivedWidth, image.Data.DerivedWidth, image.Data.DerivedHeight, page.ToDerivative!)));
            // A pin to another object (or a derivative pin) never reads the normalized page.
            Assert.False((await disabled.ResolvePinnedAsync(workspace, image, pin with { NormalizedSha256 = "0" }, default)).Normalized);
            Assert.False((await disabled.ResolvePinnedAsync(workspace, image, new PageSpacePin(0, image.Data.DerivedSha256), default)).Normalized);
        }
        finally
        {
            fixtures.Remove(workspace);
            faults.Reset(800, 2400);
        }
    }

    [Theory]
    [InlineData(null, null, null, true, 1, 6_000_000L)]
    [InlineData("False", "2", "1000000", false, 2, 1_000_000L)]
    [InlineData(" true ", "4", "6000000", true, 4, 6_000_000L)]
    public void Normalization_options_are_parsed_strictly(string? enabled, string? threads, string? maxPixels, bool expectedEnabled,
        int expectedThreads, long expectedMaxPixels)
        => Assert.Equal(new ReceiptNormalizationOptions(expectedEnabled, expectedThreads, expectedMaxPixels),
            ReceiptNormalizationOptions.From(Options(enabled, threads, maxPixels)));

    [Theory]
    [InlineData("0", null, null)]
    [InlineData("off", null, null)]
    [InlineData("yes", null, null)]
    [InlineData(null, "8", null)]
    [InlineData(null, "one", null)]
    [InlineData(null, null, "7000000")]
    [InlineData(null, null, "-1")]
    public void Invalid_normalization_options_stop_the_startup(string? enabled, string? threads, string? maxPixels)
        => Assert.Throws<InvalidOperationException>(() => ReceiptNormalizationOptions.From(Options(enabled, threads, maxPixels)));

    private static Microsoft.Extensions.Configuration.IConfiguration Options(string? enabled, string? threads, string? maxPixels)
        => new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Imaging:Normalization:Enabled"] = enabled, ["Imaging:Normalization:Threads"] = threads,
            ["Imaging:Normalization:MaxPixels"] = maxPixels
        }).Build();

    [Fact]
    public void Page_space_pins_round_trip_and_reject_inconsistent_values()
    {
        PageSpacePin[] pins = [new(0, "a"), new(1, "b", PageGeometry.CurrentVersion, "c")];
        Assert.Equal(pins, PageSpacePin.Parse(PageSpacePin.Serialize(pins)));
        Assert.False(pins[0].Normalized);
        Assert.True(pins[1].Normalized);
        Assert.DoesNotContain("normalized\"", PageSpacePin.Serialize(pins), StringComparison.Ordinal);
        Assert.Null(PageSpacePin.Parse("{"));
        Assert.Null(PageSpacePin.Parse("""[{"pageIndex":0,"derivedSha256":"a","geometryVersion":"geometry-v1"}]"""));
        Assert.Null(PageSpacePin.Parse("""[{"pageIndex":0,"derivedSha256":""}]"""));
        Assert.Null(PageSpacePin.Parse("[null]"));
    }

    private static AiBoundingBox Box(JsonElement box) => new(box.GetProperty("x").GetDecimal(), box.GetProperty("y").GetDecimal(),
        box.GetProperty("width").GetDecimal(), box.GetProperty("height").GetDecimal());

    private static bool HasNormalized(JsonElement image)
        => image.TryGetProperty("normalized", out var normalized) && normalized.ValueKind != JsonValueKind.Null;

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<byte[]> ReadAsync(IObjectStorage storage, Guid workspace, Guid key)
    {
        await using var stream = storage.OpenRead(workspace, key);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private AsyncServiceScope Scoped(Guid workspace)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
        return scope;
    }

    private async Task WaitAsync(Guid workspace, Guid jobId)
    {
        await using var scope = Scoped(workspace);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        ProcessingJobStatus observed;
        do
        {
            observed = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == jobId).Select(row => row.Status).SingleAsync(deadline.Token);
            if (observed is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed or ProcessingJobStatus.Cancelled) break;
            await Task.Delay(75, deadline.Token);
        } while (true);
        Assert.Equal(ProcessingJobStatus.Succeeded, observed);
    }

    private static async Task<(Guid ReceiptId, Guid DraftId, Guid JobId)> StartAsync(HttpClient client, string token, byte[] image)
    {
        using var create = await ReceiptStorageTests.CreateAsync(client, token, Guid.NewGuid().ToString("N"));
        var location = create.Headers.Location!.OriginalString;
        using var put = await ReceiptStorageTests.PutAsync(client, location, image, token);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, location + "/complete")
        {
            Content = JsonContent.Create(new { mode = "Ai", pageHashes = new[] { Hash(image) } })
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

    /// <summary>One printed priced line per segment with a box, read from the prompt's segment id.</summary>
    private static AiReceiptWireExtraction SegmentLayout(AiInput input)
    {
        var match = System.Text.RegularExpressions.Regex.Match(input.Text, @"segmentId=p(?<page>[0-9]+)-s(?<segment>[0-9]+)");
        var page = int.Parse(match.Groups["page"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var segment = $"p{page}-s{match.Groups["segment"].Value}";
        var text = $"ITEM P{page}S{match.Groups["segment"].Value} 1,00";
        return new(new AiReceiptWireMerchant(null, null, null, null, null, []),
            new AiReceiptWireDocument(null, null, null, null, null, null, null, new(null, null)), new AiReceiptCoverage([page], false),
            [new AiReceiptWireFragment("x", page, segment, 0, text, FixtureBox)],
            [new AiReceiptWireLine(1, text, "Product", null, "Unknown", null, null, "Unknown", "1.00", null, null, page, ["x"])], [], [], []);
    }

    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerOptions.Web) { Converters = { new WireBoundingBox() } };
    private static AiProviderResult Replay(AiReceiptWireExtraction value) => new(JsonSerializer.Serialize(value, WireJson), null);

    /// <summary>Writes boxes the way a model emits them: bbox_2d integers on a 0..1000 grid.</summary>
    private sealed class WireBoundingBox : System.Text.Json.Serialization.JsonConverter<AiBoundingBox>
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
