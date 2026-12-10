using System.Globalization;
using System.Text.Json;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Resolution;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace bBasket.Infrastructure.Extraction;

public interface IReceiptExtractor
{
    /// <summary>
    /// Model calls the pipeline makes for a segment read in one tile (layout + interpretation); the budget option may allow more,
    /// never less. A tall segment is read in several tiles and needs one more call per extra tile.
    /// </summary>
    const int CallsPerSegment = 2;
    /// <summary>
    /// Reads one segment. <paramref name="planningWidth"/>: the width the segment's transcription tiles are planned against (the
    /// current derivative's width for a segment of a normalized page, see HarnessReceiptExtractor.TranscriptionFor); null = the
    /// image width.
    /// </summary>
    Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, ReceiptSegmentGeometry geometry, AiInput input,
        int? planningWidth, CancellationToken ct);
}

/// <summary>
/// Per segment: the transcriber reads printed lines with positions (one call, or one per tile when the segment is much taller
/// than wide, merged deterministically), then one interpreter call assigns roles to printed fragments and tokens by ID.
/// Values, reconstruction and validation are deterministic in ReceiptReferenceAssembler.
/// </summary>
internal sealed class HarnessReceiptExtractor(AiHarness harness, ReceiptExtractionBudget? budget = null,
    AiConfigurationStore? configuration = null, IExtractionDiagnostics? diagnostics = null) : IReceiptExtractor
{
    private readonly ReceiptTranscriptionOptions transcription = (budget ?? ReceiptExtractionBudget.Default).Transcription;

    private async Task<(AiContract<AiReceiptLayout> Contract, AiProviderKind? Provider)> TranscriberContractAsync(
        ProcessingExecution execution, CancellationToken ct)
    {
        var pin = configuration is null ? null
            : await configuration.ResolvePinAsync(execution.ConfigurationVersion, AiSpecialist.ReceiptTranscriber, ct);
        return (ReceiptTranscriberContract.For(pin?.Provider), pin?.Provider);
    }

    public async Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, ReceiptSegmentGeometry geometry,
        AiInput input, int? planningWidth, CancellationToken ct)
    {
        // Structured diagnostics (ADR-36): artifacts are collected while the segment is read and flushed once at the end, on
        // every outcome. Disabled (the default) = no collector at all. Capture is best effort and never changes the result.
        var capture = diagnostics is { Enabled: true }
            ? new SegmentDiagnosticsCapture(diagnostics, new ExtractionDiagnosticScope(execution.WorkspaceId, execution.JobId,
                execution.DraftId, execution.Attempt, geometry.PageIndex, geometry.SegmentIndex))
            : null;
        try { return await ExtractCoreAsync(execution, geometry, input, planningWidth, capture, ct); }
        finally { if (capture is not null) await FlushQuietlyAsync(capture); }
    }

    /// <summary>
    /// G4c (ADR-37, M2): the tile plan of a segment cut from a normalized page. The tiling bands a segment against
    /// <c>width × MaxAspect</c> (<see cref="ReceiptTranscriptionOptions.Plan"/>); a normalized segment is narrower than the derivative it
    /// replaces, so its aspect is widened by derivative width / image width, rounded up: the band limit is the derivative's
    /// (<c>planningWidth × MaxAspect</c>) and the segment never needs more tiles, i.e. calls, than the derivative would. Unchanged
    /// when no planning width is given, when it is not wider than the image, or when the image size cannot be read.
    /// </summary>
    internal static ReceiptTranscriptionOptions TranscriptionFor(ReceiptTranscriptionOptions options, AiImage segment, int? planningWidth)
    {
        if (planningWidth is not > 0 || !ReceiptExtractionTiles.TryReadSize(segment.Bytes.ToArray(), out var width, out _) ||
            width <= 0 || planningWidth <= width)
            return options;
        var aspect = Math.Ceiling(options.MaxAspect * planningWidth.Value / width * 1_000_000m) / 1_000_000m;
        return options with { MaxAspect = aspect };
    }

    /// <summary>Longest wait for the diagnostics flush at the end of a segment.</summary>
    internal static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The flush runs in a finally block: it must never replace the job outcome or the exception in flight. It is not bound to the
    /// job token (a cancelled job still writes what it collected), has its own short timeout, and swallows everything.
    /// </summary>
    internal static async Task FlushQuietlyAsync(SegmentDiagnosticsCapture capture)
    {
        try
        {
            using var timeout = new CancellationTokenSource(FlushTimeout);
            await capture.FlushAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            _ = exception; // best effort by design (ADR-36): a lost artifact is acceptable, a changed outcome is not
        }
    }

    /// <summary>
    /// The interpreter input for the pinned contract version. The size is checked on the final prompt (UTF-8 bytes, the unit of the
    /// harness limit): null means the evidence does not fit and the segment must fail with ContextLimit before any dispatch.
    /// </summary>
    internal static string? InterpreterPrompt(ReceiptEvidence evidence, AiContract<AiReceiptReferences> contract)
    {
        var prompt = ReceiptReferenceAssembler.Prompt(evidence, contract.Version);
        return System.Text.Encoding.UTF8.GetByteCount(prompt) > AiHarness.MaxPromptBytes ? null : prompt;
    }

    private async Task<AiResult<AiReceiptExtraction>> ExtractCoreAsync(ProcessingExecution execution, ReceiptSegmentGeometry geometry,
        AiInput input, int? planningWidth, SegmentDiagnosticsCapture? capture, CancellationToken ct)
    {
        // The protocol follows the pinned provider (pin metadata), not the model name; one format per job, no retry with the other.
        var (contract, provider) = await TranscriberContractAsync(execution, ct);
        var layout = input.Images.Count == 1
            ? await ReceiptTranscription.ReadAsync(input.Images[0], TranscriptionFor(transcription, input.Images[0], planningWidth),
                (image, token) => harness.RunForJobAsync(execution, contract, new AiInput("", [image]), token, capture?.Exchange(image)),
                ct, capture is null ? null : capture.ObserveTile, capture is null ? null : capture.ObserveVetoes)
            : await harness.RunForJobAsync(execution, contract, new AiInput("", input.Images), ct, capture?.Exchange(input.Images.ToArray()));
        if (layout.Value is null) return AiResult<AiReceiptExtraction>.Fail(layout.Failure!);
        capture?.Add(null, ExtractionDiagnosticStages.LayoutMerged, layout.Value);
        // Segment-level provenance of the canonical evidence (ADR-36): the pinned transcriber contract and provider.
        // refine-v2 (GEO-INT PA): the refiner rule that decided which boxes are Refined, only where the boxes went through it.
        var provenance = new AiEvidenceProvenance(contract.Version, provider?.ToString(), TileCount: layout.Value.TileCount,
            Refiner: input.Images.Count == 1 ? ReceiptBoxRefiner.Version : null);
        if (ReceiptReferenceAssembler.Prepare(layout.Value, provenance) is not { } evidence)
            return AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.ContextLimit));
        capture?.Add(null, ExtractionDiagnosticStages.Evidence, evidence);
        var interpreter = AiContracts.Receipt;
        if (InterpreterPrompt(evidence, interpreter) is not { } prompt)
            return AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.ContextLimit));
        var roles = await harness.RunForJobAsync(execution, interpreter, new AiInput(prompt, []), ct, capture?.Exchange());
        if (roles.Value is null) return AiResult<AiReceiptExtraction>.Fail(roles.Failure!);
        var assembled = ReceiptExtractionWireMapper.ToCheckpoint(ReceiptReferenceAssembler.Assemble(evidence, roles.Value, geometry));
        capture?.AddAssembled(assembled);
        return AiResult<AiReceiptExtraction>.Success(assembled);
    }
}

internal static class ReceiptTranscriberContract
{
    /// <summary>Layout contract for a pinned provider; the native plain-text one unless the provider selects the JSON layout.</summary>
    internal static AiContract<AiReceiptLayout> For(AiProviderKind? provider)
        => provider is { } kind && AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, kind) == AiContracts.ReceiptLayoutJson.Version
            ? AiContracts.ReceiptLayoutJson : AiContracts.ReceiptLayout;
}

internal sealed class ReceiptExtractorStage(BasketDbContext db, WorkspaceScope scope, IObjectStorage objects,
    IReceiptExtractor extractor, ProcessingJobStore jobs, ReceiptExtractionBudget budget, ReceiptPageNormalizer? normalizer = null)
    : IReceiptProcessingStage
{
    public async Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken)
    {
        scope.Bind(execution.WorkspaceId);
        var ct = cancellationToken;
        var images = await db.ReceiptImages.AsNoTracking().Where(row => row.DraftId == execution.DraftId)
            .OrderBy(row => row.PageIndex).ToArrayAsync(ct);
        var checkpoints = (await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == execution.JobId)
            .ToArrayAsync(ct)).ToDictionary(row => (row.PageIndex, row.SegmentIndex));
        // G4 hook (contract C), the only one: before tiling, a page may be transcribed from its normalized derivative instead of
        // the current one. Everything stored below stays in the space of the current derivative (see Stored).
        if (await PagesAsync(execution, images, checkpoints.Count > 0, ct) is not { } pages)
            return new ProcessingResult(ProcessingOutcome.Failed);
        var observed = new List<ReceiptSegmentObservation>();

        // The segmentation is known only here: fix the job budget once (never raised afterwards), then spend within it.
        // A tall segment is transcribed in several tiles, so segments differ in cost.
        var tiles = pages.SelectMany(page => Plan(page)
            .Select(segment => budget.TilesFor(page.PlanningWidth, segment.Height))).ToArray();
        if (await jobs.FixCallBudgetAsync(execution, budget.BudgetFor(tiles), ct) is not { } callBudget)
            return new ProcessingResult(ProcessingOutcome.Failed);
        var affordable = budget.AffordableSegments(tiles, callBudget);
        // The resolution reserve belongs to the routing step: extraction retries never spend it.
        var remaining = callBudget - budget.ResolutionCalls - execution.CallsUsed;
        var ordinal = 0;
        foreach (var page in pages)
        {
            var derived = page.SourceBytes;
            foreach (var geometry in Plan(page))
            {
                ct.ThrowIfCancellationRequested();
                var stored = Stored(page, geometry);
                var withinCap = ordinal++ < affordable;
                if (checkpoints.TryGetValue((geometry.PageIndex, geometry.SegmentIndex), out var saved))
                {
                    var checkpoint = JsonSerializer.Deserialize<ReceiptSegmentObservation>(saved.ParsedJson, JsonSerializerOptions.Web);
                    observed.Add(checkpoint?.Geometry == stored ? checkpoint : new ReceiptSegmentObservation(stored, null, "CheckpointMismatch"));
                    continue;
                }
                // Segments beyond the cap, or left without budget, are kept as an observation the review turns into an anomaly.
                var calls = budget.CallsFor(budget.TilesFor(page.PlanningWidth, geometry.Height));
                if (!withinCap || remaining < calls)
                {
                    observed.Add(new ReceiptSegmentObservation(stored, null, "BudgetExceeded"));
                    continue;
                }

                ReceiptSegmentObservation observation;
                try
                {
                    if (derived is null)
                    {
                        await using var source = objects.OpenRead(execution.WorkspaceId, page.Source.DerivedKey);
                        derived = await ReceiptExtractionTiles.ReadDerivedAsync(source, page.Source.DerivedSha256, ct);
                    }
                    var bytes = ReceiptExtractionTiles.Crop(derived, page.Source, geometry);
                    var prompt = string.Create(CultureInfo.InvariantCulture, $"Current pageIndex={geometry.PageIndex}; segmentId={geometry.Id}. ") +
                        "Use this pageIndex and segmentId for all fragments. Include this page in coverage if readable.";
                    remaining -= calls;
                    var result = await extractor.ExtractAsync(execution, geometry, new AiInput(prompt, [new AiImage(bytes, "image/jpeg")]),
                        page.Normalized ? page.PlanningWidth : null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (result.Failure is { Transient: true } error)
                    {
                        observed.Add(new ReceiptSegmentObservation(stored, null, error.Code.ToString()));
                        var unprocessed = pages.SelectMany(other => Plan(other).Select(planned => (Planned: planned, Stored: Stored(other, planned))))
                            .Where(item => item.Planned.PageIndex > geometry.PageIndex || item.Planned.PageIndex == geometry.PageIndex &&
                                item.Planned.SegmentIndex > geometry.SegmentIndex);
                        observed.AddRange(unprocessed.Select(item => new ReceiptSegmentObservation(item.Stored, null, "NotProcessed")));
                        return new ProcessingResult(ProcessingOutcome.TransientFailure, error.RetryAfter,
                            new ReceiptExtractionOutput(observed, false));
                    }
                    observation = ToStored(page, Classify(geometry, result), stored);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ReceiptStorageException)
                {
                    observation = new ReceiptSegmentObservation(stored, null, "DerivedImageUnavailable");
                }

                if (!await jobs.RecordExtractionSegmentAsync(execution, observation, ct))
                    return new ProcessingResult(ProcessingOutcome.Failed);
                observed.Add(observation);
            }
        }

        var hasObservation = observed.Any(item => item.Value is not null);
        // Nothing read: name the most specific cause instead of a generic stage failure (see ExtractionFailureCause).
        var cause = hasObservation ? null : ExtractionFailureCause.From(observed.Select(item => item.Error));
        return new ProcessingResult(hasObservation ? ProcessingOutcome.Succeeded : ProcessingOutcome.Failed,
            Extraction: new ReceiptExtractionOutput(observed, observed.Count > 0 && observed.All(item => item.Error is null)), Error: cause);
    }

    /// <summary>
    /// The page space of every page, fixed once per job (G4c, ADR-37, M1) and reused by every attempt, whatever the normalizer,
    /// its switch or the geometry version say later: the checkpoints of an earlier attempt always match the plan. A job that
    /// read segments before its page space could be fixed (created before G4c) read them on the current derivatives. Null when
    /// the execution is no longer valid.
    /// </summary>
    private async Task<IReadOnlyList<TranscriptionPage>?> PagesAsync(ProcessingExecution execution, ReceiptImage[] images, bool started,
        CancellationToken ct)
    {
        if (normalizer is null) return images.Select(image => new TranscriptionPage(image, image.Data)).ToArray();
        var stored = await db.ProcessingJobs.AsNoTracking().Where(row => row.Id == execution.JobId).Select(row => row.PageSpaceJson)
            .SingleOrDefaultAsync(ct);
        if (stored is null)
        {
            var chosen = new List<TranscriptionPage>(images.Length);
            foreach (var image in images)
                chosen.Add(started ? new TranscriptionPage(image, image.Data)
                    : NoCostlier(await normalizer.ResolveAsync(execution.WorkspaceId, image, ct), budget));
            var pins = chosen.Select(PageSpacePin.For).ToArray();
            if (await jobs.PinPageSpaceAsync(execution, PageSpacePin.Serialize(pins), ct) is not { } fixedJson) return null;
            if (PageSpacePin.Parse(fixedJson) is { } fixedPins && fixedPins.SequenceEqual(pins)) return chosen;
            stored = fixedJson;
        }
        // An unreadable pin list reads every page on its current derivative (explicit CheckpointMismatch where it differs).
        var pinned = PageSpacePin.Parse(stored);
        var pages = new List<TranscriptionPage>(images.Length);
        foreach (var image in images)
            pages.Add(await normalizer.ResolvePinnedAsync(execution.WorkspaceId, image,
                pinned?.FirstOrDefault(pin => pin.PageIndex == image.PageIndex), ct));
        return pages;
    }

    /// <summary>
    /// Segments of the image that is transcribed (the normalized derivative when the page geometry is Applied), planned against
    /// the current derivative's width (<see cref="TranscriptionPage.PlanningWidth"/>; identical to before G4 for other pages).
    /// </summary>
    internal static IReadOnlyList<ReceiptSegmentGeometry> Plan(TranscriptionPage page)
    {
        if (!page.Normalized) return ReceiptExtractionTiles.Plan(page.Image);
        // Same rule as ReceiptExtractionTiles.Plan (segments at most max(1024, 2 × width) tall, 128 px overlap), with the width of
        // the current derivative instead of the cropped one (G4c, M2).
        var data = page.Source;
        var maxHeight = Math.Max(1024, page.PlanningWidth * 2);
        var segments = new List<ReceiptSegmentGeometry>();
        for (var top = 0; top < data.DerivedHeight; top += maxHeight - 128)
        {
            var height = Math.Min(maxHeight, data.DerivedHeight - top);
            segments.Add(new ReceiptSegmentGeometry(page.Image.PageIndex, segments.Count, data.DerivedHeight, top, height, data.EncodedOrigin));
            if (top + height == data.DerivedHeight) break;
        }
        return segments;
    }

    /// <summary>Segments and provider calls a page needs as planned (segments + one call per transcription tile and segment).</summary>
    internal static (int Segments, int Calls) Cost(TranscriptionPage page, ReceiptExtractionBudget budget)
    {
        var segments = Plan(page);
        return (segments.Count, segments.Sum(segment => budget.CallsFor(budget.TilesFor(page.PlanningWidth, segment.Height))));
    }

    /// <summary>
    /// G4c (ADR-37, M2): a normalized page is read only when it needs no more segments and no more calls than its current
    /// derivative; otherwise (e.g. a perspective that stretches the far end past a segment boundary) the derivative is read.
    /// </summary>
    internal static TranscriptionPage NoCostlier(TranscriptionPage page, ReceiptExtractionBudget budget)
    {
        if (!page.Normalized) return page;
        var unchanged = new TranscriptionPage(page.Image, page.Image.Data);
        var (normalized, derivative) = (Cost(page, budget), Cost(unchanged, budget));
        return normalized.Segments <= derivative.Segments && normalized.Calls <= derivative.Calls ? page : unchanged;
    }

    /// <summary>
    /// The segment geometry that is stored (checkpoint, observation, review): the planned one for a page read from its current
    /// derivative, the derivative band containing the normalized segment otherwise (contract C, G4: persisted evidence always
    /// stays in the space of the current derivative).
    /// </summary>
    private static ReceiptSegmentGeometry Stored(TranscriptionPage page, ReceiptSegmentGeometry planned)
        => page.ToDerivative is { } toDerivative
            ? NormalizedSegmentMapper.DerivativeBand(planned, page.Source.DerivedWidth, page.Image.Data.DerivedWidth,
                page.Image.Data.DerivedHeight, toDerivative)
            : planned;

    private static ReceiptSegmentObservation ToStored(TranscriptionPage page, ReceiptSegmentObservation observation,
        ReceiptSegmentGeometry stored)
        => page.ToDerivative is { } toDerivative && observation.Value is { } value
            ? observation with
            {
                Geometry = stored,
                Value = NormalizedSegmentMapper.ToBand(value, observation.Geometry, page.Source.DerivedWidth, stored,
                    page.Image.Data.DerivedWidth, toDerivative, page.GeometryVersion ?? PageGeometry.CurrentVersion)
            }
            : observation with { Geometry = stored };

    private static ReceiptSegmentObservation Classify(ReceiptSegmentGeometry geometry, AiResult<AiReceiptExtraction> result)
    {
        if (result.Value is not { } value)
            return new ReceiptSegmentObservation(geometry, null, result.Failure?.Code.ToString() ?? "MalformedOutput");
        if (ContainsNullCharacter(JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web)))
            return new ReceiptSegmentObservation(geometry, null, "UnsupportedPrintedControlCharacter");
        if (value.Fragments.Any(fragment => fragment.PageIndex != geometry.PageIndex ||
                                          (fragment.SegmentId is not null && fragment.SegmentId != geometry.Id)) ||
            value.Coverage.Pages.Any(page => page != geometry.PageIndex))
            return new ReceiptSegmentObservation(geometry, null, "InvalidSegmentReference");
        var complete = !value.Coverage.Incomplete && value.Coverage.Pages.Contains(geometry.PageIndex) && value.Fragments.Count > 0;
        return new ReceiptSegmentObservation(geometry, value, complete ? null : "IncompleteCoverage");
    }

    private static bool ContainsNullCharacter(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(property => ContainsNullCharacter(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(ContainsNullCharacter),
        JsonValueKind.String => element.GetString()?.Contains('\0') == true,
        _ => false
    };
}

/// <summary>
/// Maps the segment observation errors of an extraction in which no segment was read to the cause the job records. When several
/// segments failed differently the most actionable cause wins, in this order: NoCompliantEndpoint (the administrator must change
/// the data policy or the model), ReasoningBudgetExhausted and ExtractionTruncated (the generation budget or reasoning setting
/// is wrong), InvalidOutput (the model answered, but not in the contract), ProviderFailure (the provider failed or refused the
/// call). Errors of our own (call budget, checkpoint or image problems) have no specific cause: null keeps the generic StageFailed.
/// </summary>
internal static class ExtractionFailureCause
{
    internal static ProcessingError? From(IEnumerable<string?> segmentErrors)
        => segmentErrors.Select(Of).Where(cause => cause.HasValue).OrderBy(cause => Rank(cause!.Value)).FirstOrDefault();

    internal static ProcessingError? Of(string? segmentError) => segmentError switch
    {
        nameof(AiFailureCode.NoCompliantEndpoint) => ProcessingError.NoCompliantEndpoint,
        nameof(AiFailureCode.ReasoningBudgetExhausted) => ProcessingError.ReasoningBudgetExhausted,
        nameof(AiFailureCode.Truncated) => ProcessingError.ExtractionTruncated,
        nameof(AiFailureCode.InvalidSchema) or nameof(AiFailureCode.MalformedOutput) or nameof(AiFailureCode.InvalidOutputReference) or
            "InvalidSegmentReference" or "UnsupportedPrintedControlCharacter" => ProcessingError.InvalidOutput,
        nameof(AiFailureCode.Unavailable) or nameof(AiFailureCode.UnsupportedCapability) or nameof(AiFailureCode.RateLimited) or
            nameof(AiFailureCode.ContextLimit) or nameof(AiFailureCode.Timeout) or nameof(AiFailureCode.ProviderFailure) or
            nameof(AiFailureCode.InvalidInput) => ProcessingError.ProviderFailure,
        _ => null
    };

    private static int Rank(ProcessingError cause) => cause switch
    {
        ProcessingError.NoCompliantEndpoint => 0,
        ProcessingError.ReasoningBudgetExhausted => 1,
        ProcessingError.ExtractionTruncated => 2,
        ProcessingError.InvalidOutput => 3,
        _ => 4
    };
}

public static class ReceiptExtractionRegistration
{
    public static void AddReceiptExtraction(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddSingleton(configuration is null ? ReceiptExtractionBudget.Default : ReceiptExtractionBudget.From(configuration));
        services.AddScoped<IReceiptExtractor, HarnessReceiptExtractor>();
        // Structured extraction diagnostics (ADR-36): disabled unless a deploy registers an enabled implementation first.
        services.AddExtractionDiagnostics(configuration);
        // The job runs one composite stage: extraction, then the deterministic routing step (T25).
        services.AddOptions<AliasResolverOptions>();
        services.TryAddScoped<AliasResolver>();
        services.AddScoped<StoreResolver>();
        // G4 (ADR-37): page geometry before tiling; Imaging:Normalization:Enabled=false is the rollback switch.
        services.AddReceiptNormalization(configuration);
        services.AddScoped<ReceiptExtractorStage>();
        services.AddScoped<ReceiptResolutionStage>();
        services.AddScoped<IReceiptProcessingStage, ReceiptPipelineStage>();
    }
}
