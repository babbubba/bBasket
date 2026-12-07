using System.Data;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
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
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var latest = await db.ReceiptDraftExtractions.AsNoTracking()
            .Where(row => row.DraftId == draftId && row.ReceiptId == receiptId)
            .OrderByDescending(row => row.AppliedDraftVersion).FirstOrDefaultAsync(ct);
        if (latest is null) return TypedResults.NotFound();

        var details = JsonSerializer.Deserialize<ReceiptReviewDetails>(latest.ReviewJson, JsonSerializerOptions.Web)
                      ?? throw new InvalidOperationException("Invalid stored extraction review.");
        var fragments = await db.RawPrintedFragments.AsNoTracking().Where(row => row.DraftId == draftId &&
                row.ReceiptId == receiptId && row.Origin == FragmentOrigin.Printed)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        var edited = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == draftId && row.ReceiptId == receiptId)
            .ToArrayAsync(ct);
        var lines = edited.Select(row => new { row.LineIdentityId, row.Id }).ToArray();
        var sourceMap = details.LineSources?.ToLookup(row => row.LineIdentityId, row => row.FragmentIds)
            ?? await ReadLegacyLineSourcesAsync(db, receiptId, draftId, ct);
        var printedIds = fragments.Select(row => row.Id).ToHashSet();
        details = details with { LineSources = lines.Select(row => new ReceiptExtractionLineSource(row.LineIdentityId, row.Id,
            sourceMap[row.LineIdentityId].SelectMany(ids => ids).Where(printedIds.Contains).Distinct().ToArray()))
            .Where(row => row.FragmentIds.Count > 0).ToArray() };
        // Annotation rows follow their line the same way: by line identity, only the printed fragments that still exist.
        if (details.LineAnnotations is { } annotated)
        {
            var annotations = annotated.ToLookup(row => row.LineIdentityId, row => row.FragmentIds);
            details = details with { LineAnnotations = lines.Select(row => new ReceiptExtractionLineSource(row.LineIdentityId, row.Id,
                annotations[row.LineIdentityId].SelectMany(ids => ids).Where(printedIds.Contains).Distinct().ToArray()))
                .Where(row => row.FragmentIds.Count > 0).ToArray() };
        }
        // Visual links (GEO-G3) follow their article like the annotations: current lines, printed fragments that still exist.
        details = details with { LineLinks = ReceiptLineLinkRule.Current(details.LineLinks, lines.Select(row => row.LineIdentityId).ToHashSet(), printedIds) };
        details = details with { Resolution = CurrentResolution(details.Resolution, edited) };
        var places = fragments.ToDictionary(row => row.Id, row => (row.PageIndex, row.SegmentIndex));
        var lineSegments = (details.LineSources ?? []).Where(row => row.FragmentIds.Count > 0)
            .ToDictionary(row => row.LineIdentityId, row => places.TryGetValue(row.FragmentIds[0], out var place) ? place : (null, null));
        details = ReceiptAnomalyReview.Apply(details, edited, lineSegments);
        await transaction.CommitAsync(ct);
        return TypedResults.Ok(new ExtractionView(latest.JobId, latest.AppliedDraftVersion, latest.CoverageComplete, details,
            fragments.Select(row => new ExtractionFragment(row.Id, row.Sequence, row.PageIndex, row.SegmentIndex,
                row.RawText!, row.Kind.ToString())).ToArray()));
    }

    /// <summary>
    /// The routing result is valid for the line text it was computed for. A line edited since (or removed) keeps its identity in
    /// the list but loses its suggestions: the owner's text wins and nothing computed for the old text is offered.
    /// </summary>
    internal static ReceiptResolutionReview? CurrentResolution(ReceiptResolutionReview? resolution, IReadOnlyList<ReceiptLineVersion> current)
    {
        if (resolution is null) return null;
        var lines = current.ToDictionary(row => row.LineIdentityId);
        return resolution with
        {
            Lines = resolution.Lines.Select(line => lines.TryGetValue(line.LineIdentityId, out var row) && ReceiptLineText.Matches(line, row) ? line
                : line with
                {
                    Stale = true, Provenance = ResolutionProvenance.None, ProductId = null, FormatId = null, FormatSource = null,
                    NeedsReview = true, Candidates = [], Suggestion = null, Proposal = null, Merchandise = null
                }).ToArray()
        };
    }

    private static async Task<ILookup<Guid, IReadOnlyList<Guid>>> ReadLegacyLineSourcesAsync(BasketDbContext db,
        Guid receiptId, Guid draftId, CancellationToken ct)
    {
        var sources = await (from component in db.EconomicComponents.AsNoTracking()
            join evidence in db.EconomicEvidence.AsNoTracking() on component.Id equals evidence.ComponentId
            join line in db.ReceiptLineVersions.AsNoTracking() on component.LineVersionId equals (Guid?)line.Id
            where component.DraftId == draftId && component.ReceiptId == receiptId &&
                  line.DraftId == draftId && line.ReceiptId == receiptId &&
                  evidence.SnapshotId == draftId && evidence.ReceiptId == receiptId && !evidence.IsPublished
            select new { line.LineIdentityId, evidence.FragmentId }).ToArrayAsync(ct);
        return sources.ToLookup(row => row.LineIdentityId, row => (IReadOnlyList<Guid>)new[] { row.FragmentId });
    }

    private sealed record ExtractionView(Guid JobId, long AppliedDraftVersion, bool CoverageComplete,
        ReceiptReviewDetails Review, ExtractionFragment[] Fragments);
    private sealed record ExtractionFragment(Guid Id, int Sequence, int? PageIndex, int? SegmentIndex, string RawText, string Kind);
}
