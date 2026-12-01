using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Provider-call budget of one extraction job, proportional to the number of segments and always bounded.
/// Configuration section <c>Extraction:Budget</c>: <c>CallsPerSegment</c> (default 2: layout + interpretation),
/// <c>RepairReserve</c> (default 2: transient retries and targeted crops), <c>MaxCallsPerJob</c> (default 24).
/// The budget is computed once from the segmentation (see ProcessingJobStore.FixCallBudgetAsync) and persisted on the job.
/// </summary>
public sealed record ReceiptExtractionBudget(int CallsPerSegment = 2, int RepairReserve = 2, int MaxCallsPerJob = 24)
{
    public const string SectionName = "Extraction:Budget";
    /// <summary>Upper bound enforced by the job table, whatever the configuration says.</summary>
    public const int AbsoluteMaxCalls = 64;

    public static ReceiptExtractionBudget Default { get; } = new();

    public static ReceiptExtractionBudget From(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var budget = new ReceiptExtractionBudget(Read(section, nameof(CallsPerSegment), 2), Read(section, nameof(RepairReserve), 2),
            Read(section, nameof(MaxCallsPerJob), 24));
        return budget.Validate();
    }

    public ReceiptExtractionBudget Validate()
    {
        if (CallsPerSegment < IReceiptExtractor.CallsPerSegment || CallsPerSegment > 8)
            throw new InvalidOperationException(
                $"Extraction:Budget:CallsPerSegment must be between {IReceiptExtractor.CallsPerSegment} and 8.");
        if (RepairReserve is < 0 or > 16)
            throw new InvalidOperationException("Extraction:Budget:RepairReserve must be between 0 and 16.");
        if (MaxCallsPerJob < CallsPerSegment + RepairReserve || MaxCallsPerJob > AbsoluteMaxCalls)
            throw new InvalidOperationException(
                $"Extraction:Budget:MaxCallsPerJob must be between CallsPerSegment + RepairReserve and {AbsoluteMaxCalls}.");
        return this;
    }

    /// <summary>Budget for a job of the given segmentation: proportional, capped.</summary>
    public int BudgetFor(int segments) => (int)Math.Min(MaxCallsPerJob, (long)segments * CallsPerSegment + RepairReserve);

    /// <summary>
    /// Segments that may start: all of them when the proportional budget fits under the cap, otherwise as many as the cap leaves
    /// after the reserve. The persisted budget has the last word, so a job never processes more than what was fixed for it.
    /// </summary>
    public int AffordableSegments(int segments, int persistedBudget)
    {
        var planned = (long)segments * CallsPerSegment + RepairReserve <= MaxCallsPerJob ? segments
            : (MaxCallsPerJob - RepairReserve) / CallsPerSegment;
        return Math.Max(0, Math.Min(planned, persistedBudget / CallsPerSegment));
    }

    private static int Read(IConfigurationSection section, string key, int fallback)
        => section[key] is not { Length: > 0 } text ? fallback
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value
            : throw new InvalidOperationException($"{SectionName}:{key} must be an integer.");
}
