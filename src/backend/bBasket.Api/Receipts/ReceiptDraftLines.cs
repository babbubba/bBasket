using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class ReceiptDraftLines
{
    public static async Task ReplaceAsync(BasketDbContext db, ReceiptDraft draft, ReceiptLineInput[] input,
        DateTimeOffset now, CancellationToken ct)
    {
        var previous = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == draft.Id)
            .ToDictionaryAsync(row => row.LineIdentityId, ct);
        if (input.Any(line => line.LineIdentityId is { } id && !previous.ContainsKey(id)))
            throw new ReceiptApiException(422, "unknown_receipt_line");

        // Line edits invalidate derived draft ledger rows. Printed evidence stays intact.
        await db.EconomicEvidence.Where(row => row.SnapshotId == draft.Id && !row.IsPublished).ExecuteDeleteAsync(ct);
        await db.EconomicComponents.Where(row => row.DraftId == draft.Id).ExecuteDeleteAsync(ct);
        await db.ReceiptLineVersions.Where(row => row.DraftId == draft.Id).ExecuteDeleteAsync(ct);
        await db.RawPrintedFragments.Where(row => row.DraftId == draft.Id && row.Origin == FragmentOrigin.Manual)
            .ExecuteDeleteAsync(ct);
        var fragmentSequence = (await db.RawPrintedFragments.Where(row => row.DraftId == draft.Id)
            .MaxAsync(row => (int?)row.Sequence, ct) ?? -1) + 1;

        for (var sequence = 0; sequence < input.Length; sequence++)
        {
            var data = input[sequence];
            var identity = data.LineIdentityId ?? Guid.NewGuid();
            previous.TryGetValue(identity, out var prior);
            if (prior is null)
            {
                db.ReceiptLineIdentities.Add(new ReceiptLineIdentity
                    { Id = identity, WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, CreatedAt = now });
            }

            var fragment = new RawPrintedFragment
            {
                Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                Origin = FragmentOrigin.Manual, Sequence = fragmentSequence++, RawText = data.Description,
                Kind = Enum.Parse<FragmentKind>(data.Kind!)
            };
            db.RawPrintedFragments.Add(fragment);

            var quantity = ReceiptInput.ReadDecimal(data.Quantity);
            var unitPrice = ReceiptInput.ReadDecimal(data.UnitPrice);
            var lineAmount = ReceiptInput.ReadDecimal(data.LineAmount);
            var keepsPrintedPrice = prior is not null && !prior.ManualUnitPrice.HasValue && unitPrice == prior.PrintedUnitPrice;
            var keepsPrintedAmount = prior is not null && !prior.ManualLineAmount.HasValue && lineAmount == prior.PrintedAmount;
            db.ReceiptLineVersions.Add(new ReceiptLineVersion
            {
                Id = prior?.Id ?? Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId,
                SnapshotId = draft.Id, LineIdentityId = identity, Sequence = sequence, Kind = Enum.Parse<ReceiptLineKind>(data.Kind!),
                RawText = prior?.RawText, ManualDescription = data.Description, ManualSourceFragmentId = fragment.Id,
                PrintedCode = prior?.PrintedCode, ProductId = prior?.ProductId, FormatId = prior?.FormatId,
                ResolutionSource = prior?.ResolutionSource ?? ValueOrigin.Unknown,
                FormatNetQuantity = prior?.FormatNetQuantity, FormatNetUnit = prior?.FormatNetUnit,
                Quantity = quantity, SaleUnit = data.SaleUnit,
                QuantitySource = prior is not null && quantity == prior.Quantity && data.SaleUnit == prior.SaleUnit
                    ? prior.QuantitySource : quantity.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown,
                PrintedUnitPrice = prior?.PrintedUnitPrice, ManualUnitPrice = keepsPrintedPrice ? null : unitPrice,
                UnitPriceSource = keepsPrintedPrice ? prior!.UnitPriceSource : unitPrice.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown,
                PrintedAmount = prior?.PrintedAmount, ManualLineAmount = keepsPrintedAmount ? null : lineAmount,
                VatRate = prior?.VatRate
            });
        }
    }

    public static ReceiptLineView View(ReceiptLineVersion line)
        => new(line.LineIdentityId, line.Id, line.Sequence, line.Kind.ToString(), line.ManualDescription ?? line.RawText,
            line.RawText, ReceiptInput.Format(line.Quantity, 6), line.SaleUnit,
            ReceiptInput.Format(line.ManualUnitPrice ?? line.PrintedUnitPrice ?? line.ComputedUnitPrice, 4),
            ReceiptInput.Format(line.ManualLineAmount ?? line.PrintedAmount, 2),
            line.QuantitySource.ToString(), line.UnitPriceSource.ToString(), line.ManualSourceFragmentId);
}
