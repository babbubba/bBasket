using System.Text.Json;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Writes the routing outcome inside the locked job commit. Only deterministic, verified evidence reaches the draft:
/// a store (verified code or unique address within the chain) and the product/format of exact lookups, always with
/// <c>ResolutionSource = VerifiedAlias</c> (never Printed). Specialist output stays a suggestion in the review JSON.
/// </summary>
internal static class ReceiptResolutionApplier
{
    /// <summary>Persists the review block (checkpoint or final) in the job's extraction review row.</summary>
    public static void Store(BasketDbContext db, ProcessingJob job, ReceiptResolutionReview review)
    {
        var row = ReadRow(db, job);
        var details = JsonSerializer.Deserialize<ReceiptReviewDetails>(row.ReviewJson, JsonSerializerOptions.Web)
                      ?? throw new InvalidOperationException("Invalid stored extraction review.");
        var warnings = details.Warnings;
        if (review.Status == ResolutionStatus.Partial && !warnings.Contains("ResolutionPartial"))
            warnings = [.. warnings, "ResolutionPartial"];
        // A recomputation that completes clears the partial marker left by the previous run.
        else if (review.Status == ResolutionStatus.Complete && warnings.Contains("ResolutionPartial"))
            warnings = warnings.Where(code => code != "ResolutionPartial").ToArray();
        row.ReviewJson = JsonSerializer.Serialize(details with { Resolution = review, Warnings = warnings }, JsonSerializerOptions.Web);
    }

    /// <summary>The extraction row the result belongs to: the job's own for an extraction job, the draft's current one for a resolution-only job.</summary>
    private static ReceiptDraftExtraction ReadRow(BasketDbContext db, ProcessingJob job)
        => job.Kind == ProcessingJobKind.Resolution
            ? db.ReceiptDraftExtractions.Where(item => item.DraftId == job.DraftId).OrderByDescending(item => item.AppliedDraftVersion).First()
            : db.ReceiptDraftExtractions.Single(item => item.JobId == job.Id);

    /// <summary>Stores the review and applies the deterministic evidence to the draft. True when the draft content changed.</summary>
    public static bool Apply(BasketDbContext db, ReceiptDraft draft, ProcessingJob job, ReceiptResolutionReview review)
    {
        Store(db, job, review);
        var changed = false;
        if (review.Store is { Kind: "Matched", StoreId: { } storeId } && draft.StoreId is null)
        {
            draft.StoreId = storeId;
            // The fingerprint identifies the receipt by store when one is known.
            draft.FiscalFingerprint = ReceiptFingerprint.For(draft);
            changed = true;
        }

        var applied = review.Lines.Where(line => line.Provenance == ResolutionProvenance.VerifiedAlias && line.ProductId is not null && !line.Stale)
            .ToDictionary(line => line.LineIdentityId);
        if (applied.Count == 0) return changed;
        var formatIds = applied.Values.Where(line => line.FormatId is not null).Select(line => line.FormatId!.Value).Distinct().ToArray();
        var formats = db.ProductFormats.Where(row => formatIds.Contains(row.Id)).ToDictionary(row => row.Id);
        foreach (var line in db.ReceiptLineVersions.Where(row => row.DraftId == draft.Id).ToList())
        {
            if (!applied.TryGetValue(line.LineIdentityId, out var entry) || line.ProductId is not null ||
                !ReceiptLineText.Matches(entry, line)) continue;
            line.ProductId = entry.ProductId;
            line.FormatId = entry.FormatId;
            line.ResolutionSource = ValueOrigin.VerifiedAlias;
            changed = true;
            if (entry.FormatId is { } formatId && formats.TryGetValue(formatId, out var format))
            {
                line.FormatNetQuantity = format.NetQuantity;
                line.FormatNetUnit = format.NetUnit;
            }
        }
        return changed;
    }
}
