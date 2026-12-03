using System.Globalization;
using System.Text.Json;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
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
    Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, ReceiptSegmentGeometry geometry, AiInput input,
        CancellationToken ct);
}

/// <summary>
/// Per segment: the transcriber reads printed lines with positions (one call, or one per tile when the segment is much taller
/// than wide, merged deterministically), then one interpreter call assigns roles to printed fragments and tokens by ID.
/// Values, reconstruction and validation are deterministic in ReceiptReferenceAssembler.
/// </summary>
internal sealed class HarnessReceiptExtractor(AiHarness harness, ReceiptExtractionBudget? budget = null,
    AiConfigurationStore? configuration = null) : IReceiptExtractor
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
        AiInput input, CancellationToken ct)
    {
        // The protocol follows the pinned provider (pin metadata), not the model name; one format per job, no retry with the other.
        var (contract, provider) = await TranscriberContractAsync(execution, ct);
        var layout = input.Images.Count == 1
            ? await ReceiptTranscription.ReadAsync(input.Images[0], transcription,
                (image, token) => harness.RunForJobAsync(execution, contract, new AiInput("", [image]), token), ct)
            : await harness.RunForJobAsync(execution, contract, new AiInput("", input.Images), ct);
        if (layout.Value is null) return AiResult<AiReceiptExtraction>.Fail(layout.Failure!);
        // Segment-level provenance of the canonical evidence (ADR-36): the pinned transcriber contract and provider.
        var provenance = new AiEvidenceProvenance(contract.Version, provider?.ToString(), TileCount: layout.Value.TileCount);
        if (ReceiptReferenceAssembler.Prepare(layout.Value, provenance) is not { } evidence)
            return AiResult<AiReceiptExtraction>.Fail(new AiFailure(AiFailureCode.ContextLimit));
        var roles = await harness.RunForJobAsync(execution, AiContracts.Receipt,
            new AiInput(ReceiptReferenceAssembler.Prompt(evidence), []), ct);
        if (roles.Value is null) return AiResult<AiReceiptExtraction>.Fail(roles.Failure!);
        return AiResult<AiReceiptExtraction>.Success(ReceiptExtractionWireMapper.ToCheckpoint(
            ReceiptReferenceAssembler.Assemble(evidence, roles.Value, geometry)));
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
    IReceiptExtractor extractor, ProcessingJobStore jobs, ReceiptExtractionBudget budget) : IReceiptProcessingStage
{
    public async Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken)
    {
        scope.Bind(execution.WorkspaceId);
        var ct = cancellationToken;
        var images = await db.ReceiptImages.AsNoTracking().Where(row => row.DraftId == execution.DraftId)
            .OrderBy(row => row.PageIndex).ToArrayAsync(ct);
        var checkpoints = (await db.ReceiptExtractionSegments.AsNoTracking().Where(row => row.JobId == execution.JobId)
            .ToArrayAsync(ct)).ToDictionary(row => (row.PageIndex, row.SegmentIndex));
        var observed = new List<ReceiptSegmentObservation>();

        // The segmentation is known only here: fix the job budget once (never raised afterwards), then spend within it.
        // A tall segment is transcribed in several tiles, so segments differ in cost.
        var tiles = images.SelectMany(image => ReceiptExtractionTiles.Plan(image)
            .Select(segment => budget.TilesFor(image.Data.DerivedWidth, segment.Height))).ToArray();
        if (await jobs.FixCallBudgetAsync(execution, budget.BudgetFor(tiles), ct) is not { } callBudget)
            return new ProcessingResult(ProcessingOutcome.Failed);
        var affordable = budget.AffordableSegments(tiles, callBudget);
        // The resolution reserve belongs to the routing step: extraction retries never spend it.
        var remaining = callBudget - budget.ResolutionCalls - execution.CallsUsed;
        var ordinal = 0;
        foreach (var image in images)
        {
            byte[]? derived = null;
            foreach (var geometry in ReceiptExtractionTiles.Plan(image))
            {
                ct.ThrowIfCancellationRequested();
                var withinCap = ordinal++ < affordable;
                if (checkpoints.TryGetValue((geometry.PageIndex, geometry.SegmentIndex), out var saved))
                {
                    var checkpoint = JsonSerializer.Deserialize<ReceiptSegmentObservation>(saved.ParsedJson, JsonSerializerOptions.Web);
                    observed.Add(checkpoint?.Geometry == geometry ? checkpoint : new ReceiptSegmentObservation(geometry, null, "CheckpointMismatch"));
                    continue;
                }
                // Segments beyond the cap, or left without budget, are kept as an observation the review turns into an anomaly.
                var calls = budget.CallsFor(budget.TilesFor(image.Data.DerivedWidth, geometry.Height));
                if (!withinCap || remaining < calls)
                {
                    observed.Add(new ReceiptSegmentObservation(geometry, null, "BudgetExceeded"));
                    continue;
                }

                ReceiptSegmentObservation observation;
                try
                {
                    if (derived is null)
                    {
                        await using var source = objects.OpenRead(execution.WorkspaceId, image.Data.DerivedKey);
                        derived = await ReceiptExtractionTiles.ReadDerivedAsync(source, image.Data.DerivedSha256, ct);
                    }
                    var bytes = ReceiptExtractionTiles.Crop(derived, image.Data, geometry);
                    var prompt = string.Create(CultureInfo.InvariantCulture, $"Current pageIndex={geometry.PageIndex}; segmentId={geometry.Id}. ") +
                        "Use this pageIndex and segmentId for all fragments. Include this page in coverage if readable.";
                    remaining -= calls;
                    var result = await extractor.ExtractAsync(execution, geometry, new AiInput(prompt, [new AiImage(bytes, "image/jpeg")]), ct);
                    ct.ThrowIfCancellationRequested();
                    if (result.Failure is { Transient: true } error)
                    {
                        observed.Add(new ReceiptSegmentObservation(geometry, null, error.Code.ToString()));
                        var unprocessed = images.SelectMany(ReceiptExtractionTiles.Plan).Where(planned =>
                            planned.PageIndex > geometry.PageIndex || planned.PageIndex == geometry.PageIndex &&
                            planned.SegmentIndex > geometry.SegmentIndex);
                        observed.AddRange(unprocessed.Select(planned => new ReceiptSegmentObservation(planned, null, "NotProcessed")));
                        return new ProcessingResult(ProcessingOutcome.TransientFailure, error.RetryAfter,
                            new ReceiptExtractionOutput(observed, false));
                    }
                    observation = Classify(geometry, result);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ReceiptStorageException)
                {
                    observation = new ReceiptSegmentObservation(geometry, null, "DerivedImageUnavailable");
                }

                if (!await jobs.RecordExtractionSegmentAsync(execution, observation, ct))
                    return new ProcessingResult(ProcessingOutcome.Failed);
                observed.Add(observation);
            }
        }

        var hasObservation = observed.Any(item => item.Value is not null);
        // Nothing read and the provider refused for its data policy: say so instead of a generic stage failure.
        ProcessingError? cause = !hasObservation && observed.Any(item => item.Error == nameof(AiFailureCode.NoCompliantEndpoint))
            ? ProcessingError.NoCompliantEndpoint : null;
        return new ProcessingResult(hasObservation ? ProcessingOutcome.Succeeded : ProcessingOutcome.Failed,
            Extraction: new ReceiptExtractionOutput(observed, observed.Count > 0 && observed.All(item => item.Error is null)), Error: cause);
    }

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

public static class ReceiptExtractionRegistration
{
    public static void AddReceiptExtraction(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddSingleton(configuration is null ? ReceiptExtractionBudget.Default : ReceiptExtractionBudget.From(configuration));
        services.AddScoped<IReceiptExtractor, HarnessReceiptExtractor>();
        // Structured extraction diagnostics (ADR-36): disabled unless a deploy registers an enabled implementation first.
        services.TryAddSingleton<IExtractionDiagnostics>(DisabledExtractionDiagnostics.Instance);
        // The job runs one composite stage: extraction, then the deterministic routing step (T25).
        services.AddOptions<AliasResolverOptions>();
        services.TryAddScoped<AliasResolver>();
        services.AddScoped<StoreResolver>();
        services.AddScoped<ReceiptExtractorStage>();
        services.AddScoped<ReceiptResolutionStage>();
        services.AddScoped<IReceiptProcessingStage, ReceiptPipelineStage>();
    }
}
