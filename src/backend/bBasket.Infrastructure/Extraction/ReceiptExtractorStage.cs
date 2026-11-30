using System.Globalization;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace bBasket.Infrastructure.Extraction;

public interface IReceiptExtractor
{
    Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, AiInput input, CancellationToken ct);
}

internal sealed class HarnessReceiptExtractor(AiHarness harness) : IReceiptExtractor
{
    public Task<AiResult<AiReceiptExtraction>> ExtractAsync(ProcessingExecution execution, AiInput input, CancellationToken ct)
        => harness.RunForJobAsync(execution, AiContracts.Receipt, input, ct);
}

internal sealed class ReceiptExtractorStage(BasketDbContext db, WorkspaceScope scope, IObjectStorage objects,
    IReceiptExtractor extractor, ProcessingJobStore jobs) : IReceiptProcessingStage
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
        var remaining = execution.CallBudget - execution.CallsUsed;
        foreach (var image in images)
        {
            byte[]? derived = null;
            foreach (var geometry in ReceiptExtractionTiles.Plan(image))
            {
                ct.ThrowIfCancellationRequested();
                if (checkpoints.TryGetValue((geometry.PageIndex, geometry.SegmentIndex), out var saved))
                {
                    var checkpoint = JsonSerializer.Deserialize<ReceiptSegmentObservation>(saved.ParsedJson, JsonSerializerOptions.Web);
                    observed.Add(checkpoint?.Geometry == geometry ? checkpoint : new ReceiptSegmentObservation(geometry, null, "CheckpointMismatch"));
                    continue;
                }
                if (remaining <= 0)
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
                        "Every fragment must use this pageIndex and segmentId. Report this page in coverage if readable. " +
                        "Boxes are bbox_2d integers 0..1000 on the supplied image. For fiscal fields include exact printed evidence and its fieldPath. " +
                        "Never duplicate a payment or discount as a purchase line.";
                    remaining--;
                    var result = await extractor.ExtractAsync(execution, new AiInput(prompt, [new AiImage(bytes, "image/jpeg")]), ct);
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
        return new ProcessingResult(hasObservation ? ProcessingOutcome.Succeeded : ProcessingOutcome.Failed,
            Extraction: new ReceiptExtractionOutput(observed, observed.Count > 0 && observed.All(item => item.Error is null)));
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
    public static void AddReceiptExtraction(this IServiceCollection services)
    {
        services.AddScoped<IReceiptExtractor, HarnessReceiptExtractor>();
        services.AddScoped<IReceiptProcessingStage, ReceiptExtractorStage>();
    }
}
