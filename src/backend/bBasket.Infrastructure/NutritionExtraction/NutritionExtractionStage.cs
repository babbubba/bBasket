using System.Security.Cryptography;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.NutritionExtraction;

/// <summary>
/// One vision call for all label images of a capture (at most three, EXIF-free derived JPEGs): a nutrition table often
/// spans two photos, and one call lets the model keep the columns of one table together. The call goes through the
/// harness (pinned model, contract nutrition-extract-v2, schema validation) after a durable budget reservation. Output
/// that violates the contract earns exactly one more call; transient provider failures are retried by the job state machine.
/// </summary>
internal sealed class NutritionExtractionStage(BasketDbContext db, WorkspaceScope scope, IObjectStorage objects, AiHarness harness,
    NutritionJobStore jobs, ILogger<NutritionExtractionStage> logger)
{
    public async Task<NutritionResult> ExecuteAsync(NutritionExecution execution, CancellationToken ct)
    {
        scope.Bind(execution.WorkspaceId);
        var images = await db.NutritionImages.AsNoTracking().Where(row => row.CaptureId == execution.CaptureId)
            .OrderBy(row => row.PageIndex).ToArrayAsync(ct);
        if (images.Length is 0 or > NutritionExtractionDefaults.MaxImages) return Fail(NutritionJobError.ImageUnavailable);

        var payload = new List<AiImage>();
        try
        {
            foreach (var image in images)
            {
                await using var source = objects.OpenRead(execution.WorkspaceId, image.Data.DerivedKey);
                using var buffer = new MemoryStream();
                await source.CopyToAsync(buffer, ct);
                var bytes = buffer.ToArray();
                if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), image.Data.DerivedSha256, StringComparison.Ordinal))
                    return Fail(NutritionJobError.ImageUnavailable);
                payload.Add(new AiImage(bytes, "image/jpeg"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ReceiptStorageException)
        {
            return Fail(NutritionJobError.ImageUnavailable);
        }

        var input = new AiInput($"Nutrition label photos: {payload.Count} image(s), image_index 0 to {payload.Count - 1} in the order sent.", payload);
        var invalid = false;
        for (var made = 0;; made++)
        {
            if (execution.CallsUsed + made >= execution.CallBudget)
                return Fail(invalid ? NutritionJobError.InvalidOutput : NutritionJobError.BudgetExceeded);

            var result = await harness.RunReservedAsync(AiContracts.Nutrition, execution.ConfigurationVersion, execution.JobId,
                execution.DeadlineAt, input, token => jobs.ReserveCallAsync(execution, token), ct,
                execution.WorkspaceId, execution.Attempt, execution.Generation, execution.CallsUsed + made + 1);
            if (result.Value is { } extraction)
            {
                try
                {
                    var mapped = NutritionExtractionMapper.Map(extraction, payload.Count);
                    logger.LogInformation("Nutrition extraction mapped {Bases} bases, {Values} values, {Notes} notes.",
                        mapped.Profile.Bases.Length, mapped.ValueCount, mapped.Report.Notes.Length);
                    // A valid answer without a usable value is not a draft: the owner enters the table by hand.
                    return mapped.ValueCount == 0
                        ? new NutritionResult(NutritionOutcome.Failed, NutritionJobError.NothingExtracted, Mapped: mapped)
                        : new NutritionResult(NutritionOutcome.Succeeded, Mapped: mapped);
                }
                catch (NutritionValidationException)
                {
                    invalid = true;
                    continue;
                }
            }

            var failure = result.Failure!;
            switch (failure.Code)
            {
                case AiFailureCode.Cancelled:
                    ct.ThrowIfCancellationRequested();
                    return Fail(NutritionJobError.ProviderUnavailable);
                case AiFailureCode.BudgetExceeded:
                    return Fail(invalid ? NutritionJobError.InvalidOutput : NutritionJobError.BudgetExceeded);
                case AiFailureCode.InvalidSchema or AiFailureCode.MalformedOutput or AiFailureCode.Truncated or
                    AiFailureCode.InvalidOutputReference or AiFailureCode.ProviderFailure:
                    invalid = true;
                    continue;
                case AiFailureCode.InvalidInput or AiFailureCode.ContextLimit:
                    return Fail(NutritionJobError.ImageUnavailable);
                case AiFailureCode.NoCompliantEndpoint:
                    return Fail(NutritionJobError.NoCompliantEndpoint);
                case AiFailureCode.Timeout when !failure.Transient:
                    return Fail(NutritionJobError.DeadlineExpired);
            }
            return failure.Transient
                ? new NutritionResult(NutritionOutcome.Transient, RetryAfter: failure.RetryAfter)
                : Fail(NutritionJobError.ProviderUnavailable);
        }
    }

    private static NutritionResult Fail(NutritionJobError error) => new(NutritionOutcome.Failed, error);
}
