using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class ReceiptExtractionEndpoints
{
    public static void MapReceiptExtraction(this RouteGroupBuilder api)
    {
        api.MapGet("/receipts/{receiptId:guid}/drafts/{draftId:guid}/extraction", ReadAsync)
            .RequireAuthorization(BasketPolicies.Workspace).WithTags("Receipts").WithName("ReadReceiptExtraction")
            .WithSummary("Read the draft's extracted fragments, evidence and coverage status.")
            .Produces<ExtractionView>().ProducesProblem(404);
    }

    private static async Task<IResult> ReadAsync(Guid receiptId, Guid draftId, BasketDbContext db, CancellationToken ct)
    {
        var latest = await db.ReceiptDraftExtractions.AsNoTracking()
            .Where(row => row.DraftId == draftId && row.ReceiptId == receiptId)
            .OrderByDescending(row => row.AppliedDraftVersion).FirstOrDefaultAsync(ct);
        if (latest is null) return TypedResults.NotFound();

        var details = JsonSerializer.Deserialize<ReceiptReviewDetails>(latest.ReviewJson, JsonSerializerOptions.Web)
                      ?? throw new InvalidOperationException("Invalid stored extraction review.");
        var fragments = await db.RawPrintedFragments.AsNoTracking().Where(row => row.DraftId == draftId &&
                row.ReceiptId == receiptId && row.Origin == FragmentOrigin.Printed)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        return TypedResults.Ok(new ExtractionView(latest.JobId, latest.AppliedDraftVersion, latest.CoverageComplete, details,
            fragments.Select(row => new ExtractionFragment(row.Id, row.Sequence, row.PageIndex, row.SegmentIndex,
                row.RawText!, row.Kind.ToString())).ToArray()));
    }

    private sealed record ExtractionView(Guid JobId, long AppliedDraftVersion, bool CoverageComplete,
        ReceiptReviewDetails Review, ExtractionFragment[] Fragments);
    private sealed record ExtractionFragment(Guid Id, int Sequence, int? PageIndex, int? SegmentIndex, string RawText, string Kind);
}
