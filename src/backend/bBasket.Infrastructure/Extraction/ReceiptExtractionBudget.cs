using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// How a tall segment is transcribed: a segment taller than <see cref="MaxAspect"/> times its width is read in balanced
/// horizontal tiles that overlap by <see cref="OverlapPixels"/>, each tile one transcriber call. Section
/// <c>Extraction:Transcription</c>: <c>MaxAspect</c> (default 1.4, height over width) and <c>OverlapPixels</c> (default 96).
/// The transcriber places boxes and keeps all rows reliably only on images that are not much taller than wide.
/// </summary>
public sealed record ReceiptTranscriptionOptions(decimal MaxAspect = 1.4m, int OverlapPixels = 96)
{
    public const string SectionName = "Extraction:Transcription";
    /// <summary>Upper bound on tiles per segment, whatever the aspect says (a segment is at most twice as tall as wide, or 1024 px).</summary>
    public const int MaxTiles = 6;

    public static ReceiptTranscriptionOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var defaults = new ReceiptTranscriptionOptions();
        var aspect = section[nameof(MaxAspect)] is not { Length: > 0 } text ? defaults.MaxAspect
            : decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ? parsed
            : throw new InvalidOperationException($"{SectionName}:{nameof(MaxAspect)} must be a decimal number.");
        var overlap = section[nameof(OverlapPixels)] is not { Length: > 0 } value ? defaults.OverlapPixels
            : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var pixels) ? pixels
            : throw new InvalidOperationException($"{SectionName}:{nameof(OverlapPixels)} must be an integer.");
        return new ReceiptTranscriptionOptions(aspect, overlap).Validate();
    }

    public ReceiptTranscriptionOptions Validate()
    {
        if (MaxAspect is < 1m or > 10m)
            throw new InvalidOperationException($"{SectionName}:{nameof(MaxAspect)} must be between 1 and 10.");
        if (OverlapPixels is < 0 or > 512)
            throw new InvalidOperationException($"{SectionName}:{nameof(OverlapPixels)} must be between 0 and 512.");
        return this;
    }

    /// <summary>
    /// Bands (top, height in pixels) a segment of the given size is transcribed in: one band covering the segment when it is
    /// not taller than <see cref="MaxAspect"/> times its width, otherwise the smallest number of balanced bands, each at most
    /// that tall once the overlap is counted, the first at the top and the last at the bottom edge.
    /// </summary>
    public IReadOnlyList<TranscriptionBand> Plan(int width, int height)
    {
        if (width <= 0 || height <= 0 || height <= width * MaxAspect) return [new TranscriptionBand(0, Math.Max(height, 0))];
        var limit = width * MaxAspect;
        var count = 2;
        while (count < MaxTiles && (height + (count - 1) * OverlapPixels) / (decimal)count > limit) count++;
        var tile = Math.Min(height, (int)Math.Ceiling((height + (count - 1) * OverlapPixels) / (decimal)count));
        var step = (height - tile) / (decimal)(count - 1);
        return [.. Enumerable.Range(0, count).Select(index => new TranscriptionBand(
            index == count - 1 ? height - tile : (int)Math.Round(index * step, MidpointRounding.AwayFromZero), tile))];
    }
}

/// <summary>One horizontal band of a segment, in pixels of the segment.</summary>
public readonly record struct TranscriptionBand(int Top, int Height);

/// <summary>
/// Provider-call budget of one receipt job, proportional to the number of calls its segments need and always bounded.
/// Configuration section <c>Extraction:Budget</c>: <c>CallsPerSegment</c> (default 2: layout + interpretation of a segment read in
/// one tile; a segment read in several tiles needs one more call per extra tile, see <see cref="CallsFor"/>),
/// <c>RepairReserve</c> (default 2: transient retries and targeted crops), <c>ResolutionCalls</c> (default 6: ProductResolver and
/// MerchandiseClassifier batches of the routing step, kept apart from extraction; resolver batches of 10 lines), <c>MaxCallsPerJob</c> (default 30: 11 single-tile segments plus repair and resolution reserves).
/// The tile plan is <c>Extraction:Transcription</c> (see <see cref="ReceiptTranscriptionOptions"/>).
/// The budget is computed once from the segmentation (see ProcessingJobStore.FixCallBudgetAsync) and persisted on the job.
/// </summary>
public sealed record ReceiptExtractionBudget(int CallsPerSegment = 2, int RepairReserve = 2, int MaxCallsPerJob = 30,
    int ResolutionCalls = 6)
{
    public const string SectionName = "Extraction:Budget";
    /// <summary>Upper bound enforced by the job table, whatever the configuration says.</summary>
    public const int AbsoluteMaxCalls = 64;

    public ReceiptTranscriptionOptions Transcription { get; init; } = new();

    public static ReceiptExtractionBudget Default { get; } = new();

    public static ReceiptExtractionBudget From(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var budget = new ReceiptExtractionBudget(Read(section, nameof(CallsPerSegment), 2), Read(section, nameof(RepairReserve), 2),
            Read(section, nameof(MaxCallsPerJob), 30), Read(section, nameof(ResolutionCalls), 6))
        {
            Transcription = ReceiptTranscriptionOptions.From(configuration)
        };
        return budget.Validate();
    }

    public ReceiptExtractionBudget Validate()
    {
        if (CallsPerSegment < IReceiptExtractor.CallsPerSegment || CallsPerSegment > 8)
            throw new InvalidOperationException(
                $"Extraction:Budget:CallsPerSegment must be between {IReceiptExtractor.CallsPerSegment} and 8.");
        if (RepairReserve is < 0 or > 16)
            throw new InvalidOperationException("Extraction:Budget:RepairReserve must be between 0 and 16.");
        if (ResolutionCalls is < 0 or > 16)
            throw new InvalidOperationException("Extraction:Budget:ResolutionCalls must be between 0 and 16.");
        if (MaxCallsPerJob < CallsPerSegment + RepairReserve + ResolutionCalls || MaxCallsPerJob > AbsoluteMaxCalls)
            throw new InvalidOperationException(
                $"Extraction:Budget:MaxCallsPerJob must be between CallsPerSegment + RepairReserve + ResolutionCalls and {AbsoluteMaxCalls}.");
        Transcription.Validate();
        return this;
    }

    /// <summary>Tiles a segment of the given pixel size is transcribed in.</summary>
    public int TilesFor(int width, int height) => Transcription.Plan(width, height).Count;

    /// <summary>Calls one segment read in the given number of tiles needs: one per tile, plus the interpretation (and any extra the option adds).</summary>
    public int CallsFor(int tiles) => CallsPerSegment + Math.Max(1, tiles) - 1;

    /// <summary>Budget for a job of the given segmentation, all segments read in one tile.</summary>
    public int BudgetFor(int segments) => (int)Math.Min(MaxCallsPerJob, (long)segments * CallsPerSegment + RepairReserve + ResolutionCalls);

    /// <summary>Budget for a job whose segments are read in the given numbers of tiles: calls + repair reserve + resolution reserve, capped.</summary>
    public int BudgetFor(IReadOnlyList<int> tilesPerSegment)
        => (int)Math.Min(MaxCallsPerJob, tilesPerSegment.Sum(tiles => (long)CallsFor(tiles)) + RepairReserve + ResolutionCalls);

    public int AffordableSegments(int segments, int persistedBudget) => AffordableSegments(Enumerable.Repeat(1, segments).ToArray(), persistedBudget);

    /// <summary>
    /// Leading segments that may start: all of them when the proportional budget fits under the cap, otherwise as many as the cap
    /// leaves after both reserves. The persisted budget has the last word, so a job never processes more than what was fixed for it,
    /// and the resolution reserve is never spent on extraction. A segment that does not fit stops the run: it and the rest are over budget.
    /// </summary>
    public int AffordableSegments(IReadOnlyList<int> tilesPerSegment, int persistedBudget)
    {
        var calls = tilesPerSegment.Select(CallsFor).ToArray();
        var allowance = persistedBudget - ResolutionCalls;
        if (calls.Sum(count => (long)count) + RepairReserve + ResolutionCalls > MaxCallsPerJob)
            allowance = Math.Min(allowance, MaxCallsPerJob - RepairReserve - ResolutionCalls);
        long spent = 0;
        var affordable = 0;
        foreach (var count in calls)
        {
            if (spent + count > allowance) break;
            spent += count;
            affordable++;
        }
        return affordable;
    }

    private static int Read(IConfigurationSection section, string key, int fallback)
        => section[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value
            : throw new InvalidOperationException($"{SectionName}:{key} must be an integer.");
}
