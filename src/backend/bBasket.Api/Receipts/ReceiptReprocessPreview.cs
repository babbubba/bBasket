using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// What a reprocess started now would pin. <c>ConfigurationVersion</c> is the AI configuration revision version (0 = built-in
/// defaults, nothing saved yet). <c>Available</c> is false when no usable provider is configured for the specialists extraction
/// needs (the reprocess would fail at once). <c>SameAsLastFailed</c> is true when the latest extraction attempt of the receipt failed for a configuration-related
/// cause and its specialists were pinned exactly as they would be now, so a retry is expected to fail the same way.
/// </summary>
internal sealed record ReprocessPreviewView(Guid ReceiptId, bool Available, string? UnavailableReason, long ConfigurationVersion,
    ReprocessSpecialistView[] Specialists, ReprocessFailedJobView? LastFailedJob, bool SameAsLastFailed);

/// <param name="Phase">"Extraction" (transcriber and extractor) or "Resolution" (routing specialists).</param>
/// <param name="Reasoning">Pinned reasoning setting; null = the revision predates per-specialist reasoning (legacy behaviour).</param>
/// <param name="MaxOutputTokens">Pinned generation budget (reasoning + visible output); null = the contract's default budget.</param>
internal sealed record ReprocessSpecialistView(string Specialist, string Phase, string Provider, string Model, string ContractVersion,
    ReprocessReasoningView? Reasoning, int? MaxOutputTokens);

internal sealed record ReprocessReasoningView(string Mode, string? Effort, int? MaxTokens);

internal sealed record ReprocessFailedJobView(Guid JobId, Guid DraftId, string? ErrorCode, DateTimeOffset FailedAt,
    ReceiptExtractionFailureView? Failure);

/// <summary>
/// Read-only preview for the reprocess confirmation. It authorizes like the reprocess itself (workspace member, receipt of the
/// workspace, not voided), never creates a draft or a job and never changes the configuration.
/// </summary>
internal sealed class ReceiptReprocessPreview(BasketDbContext db, IServiceProvider services)
{
    private static readonly (AiSpecialist Specialist, string Phase)[] Specialists =
    [
        (AiSpecialist.ReceiptTranscriber, "Extraction"), (AiSpecialist.ReceiptExtractor, "Extraction"),
        (AiSpecialist.ProductResolver, "Resolution"), (AiSpecialist.MerchandiseClassifier, "Resolution")
    ];

    internal async Task<ReprocessPreviewView> ReadAsync(Guid receiptId, CancellationToken ct)
    {
        var receipt = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == receiptId, ct)
            ?? throw new ReceiptApiException(404, "not_found");
        if (receipt.Status == ReceiptStatus.Voided) throw new ReceiptApiException(409, "receipt_voided");
        var last = await db.ProcessingJobs.AsNoTracking().Where(row => row.ReceiptId == receiptId &&
                row.Kind == ProcessingJobKind.Extraction && row.Status == ProcessingJobStatus.Failed)
            .OrderByDescending(row => row.CreatedAt).FirstOrDefaultAsync(ct);
        // Only the most recent extraction attempt (cancelled ones do not count) can make a retry "the same": a later success, or
        // a failure unrelated to the configuration (deadline, recovery, call budget, generic stage error, transient), cannot.
        var latest = await db.ProcessingJobs.AsNoTracking().Where(row => row.ReceiptId == receiptId &&
                row.Kind == ProcessingJobKind.Extraction && row.Status != ProcessingJobStatus.Cancelled)
            .OrderByDescending(row => row.CreatedAt).FirstOrDefaultAsync(ct);
        var comparable = latest is { Status: ProcessingJobStatus.Failed, LastError: ProcessingError.ReasoningBudgetExhausted or
            ProcessingError.ExtractionTruncated or ProcessingError.InvalidOutput or ProcessingError.NoCompliantEndpoint or
            ProcessingError.ProviderFailure } ? latest : null;
        var failed = last is null ? null : new ReprocessFailedJobView(last.Id, last.DraftId, last.LastError?.ToString(), last.UpdatedAt,
            (await ReceiptExtractionStatus.ForJobAsync(db, last, ct))?.Failure);

        if (services.GetService<AiConfigurationStore>() is not { } store || services.GetService<ReceiptProcessingQueue>() is null)
            return new ReprocessPreviewView(receiptId, false, "processing_unavailable", 0, [], failed, false);

        var snapshot = await store.PinCurrentAsync(ct);
        var version = (await store.GetAsync(ct)).Version;
        var current = new List<(AiSpecialist Specialist, string Phase, AiModelPin? Pin)>();
        foreach (var (specialist, phase) in Specialists)
            current.Add((specialist, phase, await store.ResolvePinAsync(snapshot, specialist, ct)));
        var available = current.Where(row => row.Phase == "Extraction").All(row => row.Pin is not null);

        var same = false;
        if (comparable is not null && available)
        {
            same = true;
            foreach (var (specialist, _, pin) in current)
            {
                var before = await store.ResolvePinAsync(comparable.ConfigurationVersion, specialist, ct);
                // Equal pins are not enough: a provider whose URL, key or switch changed since the failed job is another setup.
                if (before != pin || before is not null && !store.ProviderSettingsCurrent(comparable.ConfigurationVersion, before)) same = false;
            }
        }

        return new ReprocessPreviewView(receiptId, available, available ? null : "ai_configuration_unavailable", version,
            current.Where(row => row.Pin is not null).Select(row => View(row.Specialist, row.Phase, row.Pin!)).ToArray(), failed, same);
    }

    private static ReprocessSpecialistView View(AiSpecialist specialist, string phase, AiModelPin pin)
        => new(specialist.ToString(), phase, pin.Provider.ToString(), pin.Model, pin.Version,
            pin.Reasoning is { } reasoning ? new ReprocessReasoningView(reasoning.Mode.ToString(), reasoning.Effort, reasoning.MaxTokens) : null,
            pin.MaxOutputTokens);
}
