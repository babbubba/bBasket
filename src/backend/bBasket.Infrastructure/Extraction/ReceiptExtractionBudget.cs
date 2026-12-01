using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Provider-call budget of one receipt job, proportional to the number of segments and always bounded.
/// Configuration section <c>Extraction:Budget</c>: <c>CallsPerSegment</c> (default 2: layout + interpretation),
/// <c>RepairReserve</c> (default 2: transient retries and targeted crops), <c>ResolutionCalls</c> (default 4: ProductResolver and
/// MerchandiseClassifier batches of the routing step, kept apart from extraction), <c>MaxCallsPerJob</c> (default 28: 11 segments plus repair and resolution reserves).
/// The budget is computed once from the segmentation (see ProcessingJobStore.FixCallBudgetAsync) and persisted on the job.
/// </summary>
public sealed record ReceiptExtractionBudget(int CallsPerSegment = 2, int RepairReserve = 2, int MaxCallsPerJob = 28,
    int ResolutionCalls = 4)
{
    public const string SectionName = "Extraction:Budget";
    /// <summary>Upper bound enforced by the job table, whatever the configuration says.</summary>
    public const int AbsoluteMaxCalls = 64;

    public static ReceiptExtractionBudget Default { get; } = new();

    public static ReceiptExtractionBudget From(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var budget = new ReceiptExtractionBudget(Read(section, nameof(CallsPerSegment), 2), Read(section, nameof(RepairReserve), 2),
            Read(section, nameof(MaxCallsPerJob), 28), Read(section, nameof(ResolutionCalls), 4));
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
        return this;
    }

    /// <summary>Budget for a job of the given segmentation: segments × calls + repair reserve + resolution reserve, capped.</summary>
    public int BudgetFor(int segments) => (int)Math.Min(MaxCallsPerJob, (long)segments * CallsPerSegment + RepairReserve + ResolutionCalls);

    /// <summary>
    /// Segments that may start: all of them when the proportional budget fits under the cap, otherwise as many as the cap leaves
    /// after both reserves. The persisted budget has the last word, so a job never processes more than what was fixed for it,
    /// and the resolution reserve is never spent on extraction.
    /// </summary>
    public int AffordableSegments(int segments, int persistedBudget)
    {
        var planned = (long)segments * CallsPerSegment + RepairReserve + ResolutionCalls <= MaxCallsPerJob ? segments
            : (MaxCallsPerJob - RepairReserve - ResolutionCalls) / CallsPerSegment;
        return Math.Max(0, Math.Min(planned, (persistedBudget - ResolutionCalls) / CallsPerSegment));
    }

    private static int Read(IConfigurationSection section, string key, int fallback)
        => section[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value
            : throw new InvalidOperationException($"{SectionName}:{key} must be an integer.");
}
