using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// Where the extraction of a draft stands, for the review screen. <c>Outcome</c>: Completed (every segment read, coverage complete),
/// Incomplete (some text was read but segments failed or coverage is incomplete: the owner must review), Failed (no segment read:
/// the draft carries no extracted line), null (no extraction job, or one still running / cancelled).
/// </summary>
internal sealed record ReceiptExtractionStatusView(Guid JobId, string? Outcome, string? ErrorCode,
    ReceiptExtractionFailureView? Failure);

/// <summary>
/// Technical detail of a failed extraction. Specialist/provider/model come from the AI usage ledger row of the last failed call of
/// the job (null when no call was dispatched); <c>SegmentErrors</c> are the codes the failed segments recorded. Never any prompt,
/// image or model output.
/// </summary>
internal sealed record ReceiptExtractionFailureView(string? Specialist, string? Provider, string? Model, string? ContractVersion,
    string? FailureCode, string? FinishReason, long? OutputTokens, long? ReasoningTokens, string[] SegmentErrors);

internal static class ReceiptExtractionStatus
{
    internal const string Completed = "Completed", Incomplete = "Incomplete", Failed = "Failed";

    /// <summary>The status of the latest extraction job of the draft; null when the draft was never extracted.</summary>
    internal static async Task<ReceiptExtractionStatusView?> ForDraftAsync(BasketDbContext db, Guid draftId, CancellationToken ct)
    {
        var job = await db.ProcessingJobs.AsNoTracking().Where(row => row.DraftId == draftId && row.Kind == ProcessingJobKind.Extraction)
            .OrderByDescending(row => row.CreatedAt).FirstOrDefaultAsync(ct);
        return job is null ? null : await ForJobAsync(db, job, ct);
    }

    internal static async Task<ReceiptExtractionStatusView?> ForJobAsync(BasketDbContext db, ProcessingJob job, CancellationToken ct)
    {
        if (job.Kind != ProcessingJobKind.Extraction) return null;
        var error = job.Status == ProcessingJobStatus.Failed ? job.LastError?.ToString() : null;
        if (job.Status is not (ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed))
            return new ReceiptExtractionStatusView(job.Id, null, error, null);

        var row = await db.ReceiptDraftExtractions.AsNoTracking().Where(item => item.JobId == job.Id)
            .Select(item => new { item.CoverageComplete }).SingleOrDefaultAsync(ct);
        // A failed extraction writes no review row; its segment observations are the diagnostics.
        var observations = await db.ReceiptExtractionSegments.AsNoTracking().Where(item => item.JobId == job.Id)
            .Select(item => item.ParsedJson).ToArrayAsync(ct);
        var segments = observations.Select(json => JsonSerializer.Deserialize<ReceiptSegmentObservation>(json, JsonSerializerOptions.Web))
            .Where(item => item is not null).Select(item => item!).ToArray();
        var read = row is not null || segments.Any(item => item.Value is not null);
        if (read || job.Status == ProcessingJobStatus.Succeeded)
            return new ReceiptExtractionStatusView(job.Id, row?.CoverageComplete == true ? Completed : Incomplete, error, null);
        var failedSegments = segments.Select(item => item.Error).Where(code => code is not null).Select(code => code!)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new ReceiptExtractionStatusView(job.Id, Failed, error, await FailureAsync(db, job.Id, failedSegments, ct));
    }

    private static async Task<ReceiptExtractionFailureView> FailureAsync(BasketDbContext db, Guid jobId, string[] segmentErrors,
        CancellationToken ct)
    {
        var call = await db.Set<AiUsageCall>().AsNoTracking()
            .Where(row => row.OperationKind == AiOperationKind.ReceiptJob && row.OperationId == jobId &&
                          (row.ProviderOutcome == AiProviderOutcome.Failed || row.ErrorCode != null ||
                           row.ValidationOutcome != null && row.ValidationOutcome != "Validated"))
            .OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(ct);
        return call is null
            ? new ReceiptExtractionFailureView(null, null, null, null, null, null, null, null, segmentErrors)
            : new ReceiptExtractionFailureView(call.Specialist.ToString(), call.Provider.ToString(), call.ActualModel ?? call.RequestedModel,
                call.ContractVersion, call.ErrorCode ?? call.ValidationOutcome, call.FinishReason, call.OutputTokens, call.ReasoningTokens,
                segmentErrors);
    }
}
