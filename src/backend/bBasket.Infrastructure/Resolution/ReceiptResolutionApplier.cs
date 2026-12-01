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
        var row = db.ReceiptDraftExtractions.Single(item => item.JobId == job.Id);
        var details = JsonSerializer.Deserialize<ReceiptReviewDetails>(row.ReviewJson, JsonSerializerOptions.Web)
                      ?? throw new InvalidOperationException("Invalid stored extraction review.");
        var warnings = details.Warnings;
        if (review.Status == ResolutionStatus.Partial && !warnings.Contains("ResolutionPartial"))
            warnings = [.. warnings, "ResolutionPartial"];
        row.ReviewJson = JsonSerializer.Serialize(details with { Resolution = review, Warnings = warnings }, JsonSerializerOptions.Web);
    }

    public static void Apply(BasketDbContext db, ReceiptDraft draft, ProcessingJob job, ReceiptResolutionReview review)
    {
        Store(db, job, review);
        if (review.Store is { Kind: "Matched", StoreId: { } storeId } && draft.StoreId is null)
        {
            draft.StoreId = storeId;
            // The fingerprint identifies the receipt by store when one is known.
            draft.FiscalFingerprint = ReceiptFingerprint.For(draft);
        }

        var applied = review.Lines.Where(line => line.Provenance == ResolutionProvenance.VerifiedAlias && line.ProductId is not null && !line.Stale)
            .ToDictionary(line => line.LineIdentityId);
        if (applied.Count == 0) return;
        var formatIds = applied.Values.Where(line => line.FormatId is not null).Select(line => line.FormatId!.Value).Distinct().ToArray();
        var formats = db.ProductFormats.Where(row => formatIds.Contains(row.Id)).ToDictionary(row => row.Id);
        foreach (var line in db.ReceiptLineVersions.Where(row => row.DraftId == draft.Id).ToList())
        {
            if (!applied.TryGetValue(line.LineIdentityId, out var entry) || line.ProductId is not null ||
                ReceiptLineText.Hash(line) != entry.TextHash) continue;
            line.ProductId = entry.ProductId;
            line.FormatId = entry.FormatId;
            line.ResolutionSource = ValueOrigin.VerifiedAlias;
            if (entry.FormatId is { } formatId && formats.TryGetValue(formatId, out var format))
            {
                line.FormatNetQuantity = format.NetQuantity;
                line.FormatNetUnit = format.NetUnit;
            }
        }
    }
}
