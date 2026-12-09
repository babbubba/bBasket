using System.Globalization;
using System.Text.Json;
using bBasket.Api.Tests.Extraction.AmountMatrix;
using bBasket.Domain.Pricing;
using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>Which page the extraction reads: the G4 decision of the stage (normalized when the analyzer applies), or the derivative.</summary>
public enum GeoSpace
{
    /// <summary>Normalization enabled: the real analyzer decides (normalized page when Applied and not costlier, else derivative).</summary>
    Auto,
    /// <summary>Normalization disabled (rollback switch, or a page the deployment does not normalize): the current derivative.</summary>
    Derivative
}

/// <summary>One differential case: receipt size, photograph, transcriber style, interpreter quirk, box noise between calls.</summary>
internal sealed record GeoCase(int Items, GeoShot Shot, string Style, OracleQuirk Quirk = OracleQuirk.None, double PriceShift = 0,
    double Jitter = 0);

/// <summary>
/// The economic result of one case, judged against the truth: false Verified (an amount attested that is not the printed price),
/// double counts (one printed article on two lines carrying an amount), silent losses (an article missing with no anomaly naming it),
/// unflagged duplicates, ledger and coverage.
/// </summary>
internal sealed record GeoOutcome(string Space, int Lines, int Items, int Verified, IReadOnlyList<string> FalseVerified,
    IReadOnlyList<string> DoubleCounted, IReadOnlyList<string> Duplicated, IReadOnlyList<string> SilentlyLost, IReadOnlyList<string> Lost,
    string Ledger, decimal? Due, decimal Truth, bool CoverageComplete, IReadOnlyList<string> Anomalies, IReadOnlyList<string> Warnings,
    string Segments)
{
    public bool Normalized => Space.StartsWith("normalized", StringComparison.Ordinal);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"[{Space}] lines {Lines}/{Items} V{Verified} ledger {Ledger} due {Due?.ToString(CultureInfo.InvariantCulture) ?? "null"}/{Truth} " +
        $"coverage {(CoverageComplete ? "complete" : "incomplete")} anomalies [{string.Join(',', Anomalies)}] warnings [{string.Join(',', Warnings)}] " +
        $"falseVerified [{string.Join("; ", FalseVerified)}] doubleCounted [{string.Join("; ", DoubleCounted)}] duplicated [{string.Join("; ", Duplicated)}] " +
        $"silentlyLost [{string.Join("; ", SilentlyLost)}] lost [{string.Join("; ", Lost)}] | {Segments}");
}

/// <summary>
/// The extraction of ReceiptExtractorStage replayed without the job runner (promoted from the 2026-12-08 probes GeoProbePipeline and
/// GeoProbeCandidate): the real geometry analyzer and normalized encoding, the stage's own plan, tile options and mapping of every
/// observation back to the derivative band, the real tiled transcription merge, reference assembler and interpreter prompt, the real
/// ReceiptExtractionMapper on PostgreSQL (nothing saved) and the real domain ledger. The models are replaced by a fake transcriber that
/// draws the axis-aligned box around each projected printed element and by the AmountMatrix oracle interpreter.
/// </summary>
internal static class GeoPipeline
{
    private sealed record Page(string Space, byte[] Bytes, ReceiptImageData Data, IReadOnlyList<ReceiptSegmentGeometry> Segments,
        Func<double, double, (double X, double Y)> FrameToPage, Func<byte[], ReceiptTranscriptionOptions> OptionsFor,
        Func<ReceiptSegmentGeometry, ReceiptSegmentObservation, ReceiptSegmentObservation> Store);

    public static async Task<GeoOutcome> RunAsync(GeoCase item, GeoSpace space, string connection)
    {
        var receipt = new GeoReceipt(item.Items);
        using var paper = receipt.RenderPaper();
        var paperToFrame = item.Shot.PaperToFrame(GeoReceipt.PaperWidth, receipt.PaperHeight);
        var frame = item.Shot.Render(paper, paperToFrame);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(frame));
        var data = new ReceiptImageData(Guid.NewGuid(), Guid.NewGuid(), hash, hash, "image/jpeg", frame.Length, item.Shot.FrameWidth,
            item.Shot.FrameHeight, 1, item.Shot.FrameWidth, item.Shot.FrameHeight);
        var image = new ReceiptImage { PageIndex = 0, Data = data };
        var options = ReceiptExtractionBudget.Default.Transcription;
        var page = (space == GeoSpace.Auto ? Normalize(frame, image) : null)
            ?? new Page("derivative", frame, data, ReceiptExtractionTiles.Plan(image), (x, y) => (x, y), _ => options, (_, observation) => observation);

        var elements = receipt.Elements(item.Style);
        var transcriber = new GeoTranscriber(elements, (x, y) => { var f = paperToFrame.Map(x, y); return page.FrameToPage(f.X, f.Y); },
            page.Data.DerivedWidth, item.PriceShift, item.Jitter);
        var fake = new FakeAiProvider();
        var harness = new AiHarness(fake, NullLogger<AiHarness>.Instance);
        var transcriberPin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "fixture/vlm", "fixture/vlm", true,
            AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter));
        var extractorPin = new AiModelPin(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "fixture/interpreter", "fixture/interpreter",
            true, AiContracts.Receipt.Version);
        var contract = ReceiptTranscriberContract.For(transcriberPin.Provider);
        fake.Script(AiSpecialist.ReceiptTranscriber, (_, _) => Task.FromResult(new AiProviderResult(transcriber.Answer(), null)));
        fake.Script(AiSpecialist.ReceiptExtractor, (request, _) =>
            Task.FromResult(new AiProviderResult(OracleInterpreter.Answer(request.Input.Text, receipt.Truth, OracleModes.Both, item.Quirk).Json, null)));

        var observations = new List<ReceiptSegmentObservation>();
        foreach (var geometry in page.Segments)
        {
            var bytes = ReceiptExtractionTiles.Crop(page.Bytes, page.Data, geometry);
            var segmentOptions = page.OptionsFor(bytes);
            var bands = segmentOptions.Plan(page.Data.DerivedWidth, geometry.Height);
            transcriber.Tiles.AddRange(bands.Select(band => (geometry.Top + band.Top, band.Height)));
            var layout = await ReceiptTranscription.ReadAsync(new AiImage(bytes, "image/jpeg"), segmentOptions,
                (tile, token) => harness.RunAsync(contract, transcriberPin, Guid.NewGuid(), new AiInput("", [tile]), token), CancellationToken.None);
            if (layout.Value is null) { observations.Add(new(geometry, null, layout.Failure?.Code.ToString())); continue; }
            var provenance = new AiEvidenceProvenance(contract.Version, transcriberPin.Provider.ToString(), TileCount: layout.Value.TileCount);
            var evidence = ReceiptReferenceAssembler.Prepare(layout.Value, provenance)!;
            var prompt = HarnessReceiptExtractor.InterpreterPrompt(evidence, AiContracts.Receipt)!;
            var roles = await harness.RunAsync(AiContracts.Receipt, extractorPin, Guid.NewGuid(), new AiInput(prompt, []), CancellationToken.None);
            if (roles.Value is null) { observations.Add(new(geometry, null, roles.Failure?.Code.ToString())); continue; }
            var value = ReceiptExtractionWireMapper.ToCheckpoint(ReceiptReferenceAssembler.Assemble(evidence, roles.Value, geometry));
            var complete = !value.Coverage.Incomplete && value.Coverage.Pages.Contains(geometry.PageIndex) && value.Fragments.Count > 0;
            observations.Add(page.Store(geometry, new ReceiptSegmentObservation(geometry, value, complete ? null : "IncompleteCoverage")));
        }
        var output = new ReceiptExtractionOutput(observations, observations.Count > 0 && observations.All(o => o.Error is null));
        var segments = string.Join(" ", output.Segments.Select(o => $"s{o.Geometry.SegmentIndex}@{o.Geometry.Top}+{o.Geometry.Height}" +
            (o.Error is null ? "" : "!" + o.Error)));
        return await JudgeAsync(receipt, output, page.Space, segments, connection);
    }

    /// <summary>The G4 path of the stage (normalized page or null when the stage would read the derivative).</summary>
    private static Page? Normalize(byte[] frame, ReceiptImage image)
    {
        var analyzer = new OpenCvReceiptGeometryAnalyzer(new ReceiptNormalizationOptions());
        using var bitmap = SKBitmap.Decode(frame);
        using var analysis = analyzer.Analyze(bitmap);
        var geometry = analysis.Geometry;
        if (geometry.Status != PageGeometryStatus.Applied || analysis.Normalized is not { } normalized) return null;
        byte[] jpeg;
        using (var encoded = normalized.Encode(SKEncodedImageFormat.Jpeg, ReceiptPageNormalizer.JpegQuality)) jpeg = encoded.ToArray();
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(jpeg));
        var toDerivative = Homography.FromArray(geometry.ToDerivative!);
        var toNormalized = Homography.FromArray(geometry.ToNormalized!);
        var transcription = new TranscriptionPage(image, image.Data with
        {
            DerivedKey = Guid.NewGuid(), DerivedSha256 = hash, DerivedWidth = geometry.NormalizedWidth!.Value, DerivedHeight = geometry.NormalizedHeight!.Value
        }, toDerivative, geometry.Version, jpeg);
        var chosen = ReceiptExtractorStage.NoCostlier(transcription, ReceiptExtractionBudget.Default);
        if (!chosen.Normalized) return null;
        var version = chosen.GeometryVersion ?? PageGeometry.CurrentVersion;
        var options = ReceiptExtractionBudget.Default.Transcription;
        return new Page($"normalized {chosen.Source.DerivedWidth}x{chosen.Source.DerivedHeight}", jpeg, chosen.Source, ReceiptExtractorStage.Plan(chosen),
            (x, y) => toNormalized.Map(x, y),
            bytes => HarnessReceiptExtractor.TranscriptionFor(options, new AiImage(bytes, "image/jpeg"), chosen.PlanningWidth),
            (planned, observation) =>
            {
                var stored = NormalizedSegmentMapper.DerivativeBand(planned, chosen.Source.DerivedWidth, image.Data.DerivedWidth,
                    image.Data.DerivedHeight, toDerivative);
                return observation.Value is { } value
                    ? observation with { Geometry = stored, Value = NormalizedSegmentMapper.ToBand(value, planned, chosen.Source.DerivedWidth, stored,
                        image.Data.DerivedWidth, toDerivative, version) }
                    : observation with { Geometry = stored };
            });
    }

    /// <summary>The real ReceiptExtractionMapper on a disposable database (nothing saved), then the real domain ledger.</summary>
    private static async Task<GeoOutcome> JudgeAsync(GeoReceipt receipt, ReceiptExtractionOutput output, string space, string segments,
        string connection)
    {
        var scope = new WorkspaceScope();
        var workspace = Guid.NewGuid();
        scope.Bind(workspace);
        await using var db = new BasketDbContext(IntegrityDatabase.Options(connection), scope);
        var draft = new ReceiptDraft { Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = Guid.NewGuid(), Status = ReceiptDraftStatus.Processing };
        var job = new ProcessingJob { Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = draft.ReceiptId, ConfigurationVersion = "integrity" };
        ReceiptExtractionMapper.Apply(db, draft, job, output, DateTimeOffset.UtcNow);

        var lines = db.ReceiptLineVersions.Local.Where(row => row.SnapshotId == draft.Id).OrderBy(row => row.Sequence).ToArray();
        var components = db.EconomicComponents.Local.Where(row => row.SnapshotId == draft.Id).ToArray();
        var evidence = db.EconomicEvidence.Local.Where(row => row.SnapshotId == draft.Id).ToArray();
        var fragments = db.RawPrintedFragments.Local.Where(row => row.SnapshotId == draft.Id).ToArray();
        var payments = db.ReceiptPayments.Local.Where(row => row.SnapshotId == draft.Id).ToArray();
        var extraction = db.ReceiptDraftExtractions.Local.Single(row => row.DraftId == draft.Id);
        var review = JsonSerializer.Deserialize<ReceiptReviewDetails>(extraction.ReviewJson, JsonSerializerOptions.Web)!;
        var anomalies = review.Anomalies ?? [];

        var byComponent = evidence.ToLookup(row => row.ComponentId, row => row.FragmentId);
        var fragmentText = fragments.ToDictionary(row => row.Id, row => row.RawText);
        var falseVerified = new List<string>();
        var doubleCounted = new List<string>();
        var duplicated = new List<string>();
        var silentlyLost = new List<string>();
        var lost = new List<string>();
        var verified = 0;
        foreach (var item in receipt.Truth.Items)
        {
            bool Mine(string? raw) => raw is not null && raw.Split('\n').Any(part =>
                OracleInterpreter.Norm(part).StartsWith(OracleInterpreter.Norm(item.Desc), StringComparison.Ordinal));
            var expected = decimal.Parse(item.Price.Replace(',', '.'), CultureInfo.InvariantCulture);
            if (item.Kind == "Discount")
            {
                var discounts = components.Where(row => row.Kind == EconomicComponentKind.Discount && byComponent[row.Id].Any(id => Mine(fragmentText[id]))).ToArray();
                if (discounts.Length > 1) doubleCounted.Add($"discount {item.Desc} x{discounts.Length}");
                if (discounts.Length == 0) lost.Add($"discount {item.Desc}");
                continue;
            }
            var mine = lines.Where(row => Mine(row.RawText)).ToArray();
            if (mine.Length == 0)
            {
                lost.Add(item.Desc);
                if (!anomalies.Any(anomaly => anomaly.RawText is { } text && Mine(text))) silentlyLost.Add(item.Desc);
                continue;
            }
            var priced = mine.Count(line => line.PrintedAmount is not null);
            if (priced > 1) doubleCounted.Add($"{item.Desc} x{priced} [{string.Join(',', mine.Select(m => $"{m.PrintedAmount}/{m.AmountAssociation}"))}]");
            if (mine.Length > 1) duplicated.Add($"{item.Desc} x{mine.Length}");
            foreach (var line in mine)
            {
                if (line.AmountAssociation != LineAmountAssociation.Verified) continue;
                verified++;
                if (line.PrintedAmount != expected) falseVerified.Add($"{item.Desc} Verified {line.PrintedAmount} (printed {item.Price})");
            }
        }

        var ledger = Ledger(draft, lines, components, evidence, fragments, payments, extraction.CoverageComplete);
        var truth = decimal.Parse(receipt.Truth.Total.Amount.Replace(',', '.'), CultureInfo.InvariantCulture);
        return new GeoOutcome(space, lines.Length, receipt.Truth.Items.Count(i => i.Kind == "Item"), verified, falseVerified, doubleCounted,
            duplicated, silentlyLost, lost, ledger.Status.ToString(), ledger.ComputedDue, truth, extraction.CoverageComplete,
            [.. anomalies.GroupBy(a => a.Code).Select(g => $"{g.Key}x{g.Count()}")],
            [.. review.Warnings.Where(w => w != "IncompleteCoverage")], segments);
    }

    private static ReceiptLedgerResult Ledger(ReceiptDraft draft, ReceiptLineVersion[] lines, ReceiptEconomicComponent[] components,
        EconomicEvidence[] evidence, RawPrintedFragment[] fragments, ReceiptPayment[] payments, bool coverage)
    {
        var byComponent = evidence.ToLookup(row => row.ComponentId);
        var input = new ReceiptLedgerInput(draft.PurchaseDate, draft.Currency, draft.DeclaredTotal,
            fragments.Select(row => new LedgerFragment(row.Id, row.Kind switch
            {
                FragmentKind.Informational => LedgerFragmentKind.Informational, FragmentKind.Payment => LedgerFragmentKind.Payment,
                FragmentKind.Unknown => LedgerFragmentKind.Unknown, _ => LedgerFragmentKind.Economic
            })).ToArray(),
            lines.Select(row => new LedgerLine(row.Id, Enum.Parse<LedgerLineKind>(row.Kind.ToString()), row.Quantity,
                row.ManualUnitPrice ?? row.PrintedUnitPrice ?? row.ComputedUnitPrice, row.ManualLineAmount ?? row.PrintedAmount)).ToArray(),
            components.Select(row => new LedgerComponent(row.Id, row.EventKey, row.PrimarySourceFragmentId,
                Enum.Parse<LedgerComponentKind>(row.Kind.ToString()), Enum.Parse<LedgerInclusion>(row.Inclusion.ToString()),
                row.SignedAmount, row.LineVersionId, row.ParentComponentId, row.Reason,
                byComponent[row.Id].Where(item => item.FragmentId != row.PrimarySourceFragmentId).Select(item => item.FragmentId).ToArray(),
                row.SourceAllocation)).ToArray(),
            payments.Select(row => new LedgerPayment(row.AppliedAmount, row.Tendered, row.Change, row.Id)).ToArray(),
            coverage, false, false);
        return ReceiptLedger.Evaluate(input);
    }
}

/// <summary>
/// A migrated disposable PostgreSQL database of its own (dropped at the end), so the differential matrix runs in parallel with the
/// web-host collection. Requires BBASKET_TEST_POSTGRES like every PostgresFact.
/// </summary>
public sealed class IntegrityDatabase : IAsyncLifetime
{
    internal string? Connection { get; } = Isolated(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable));

    private static string? Isolated(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        return new Npgsql.NpgsqlConnectionStringBuilder(configured)
        {
            Database = "integrity_" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()
        }.ConnectionString;
    }

    internal static DbContextOptions<BasketDbContext> Options(string connection)
        => new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options;

    public async Task InitializeAsync()
    {
        if (Connection is null) return;
        await using var db = new BasketDbContext(Options(Connection));
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (Connection is null) return;
        // Only this database's pool: the web-host collection may still be running on its own database.
        await using (var pooled = new Npgsql.NpgsqlConnection(Connection)) Npgsql.NpgsqlConnection.ClearPool(pooled);
        await using var db = new BasketDbContext(Options(Connection));
        await db.Database.EnsureDeletedAsync();
    }
}

[CollectionDefinition(nameof(IntegrityDatabase))]
public sealed class IntegrityDatabaseCollection : ICollectionFixture<IntegrityDatabase>
{
}
