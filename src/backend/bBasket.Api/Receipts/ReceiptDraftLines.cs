using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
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

        var pickedProducts = input.Where(line => line.ResolutionChange == true && line.ProductId.HasValue)
            .Select(line => line.ProductId!.Value).Distinct().ToArray();
        var verifiedProducts = pickedProducts.Length == 0 ? [] : await db.CommercialProducts.AsNoTracking()
            .Where(row => pickedProducts.Contains(row.Id) && row.Status == CatalogStatus.Verified)
            .Select(row => row.Id).ToListAsync(ct);
        var pickedFormats = input.Where(line => line.ResolutionChange == true && line.FormatId.HasValue)
            .Select(line => line.FormatId!.Value).Distinct().ToArray();
        var verifiedFormats = pickedFormats.Length == 0 ? new Dictionary<Guid, ProductFormat>() : await db.ProductFormats
            .AsNoTracking().Where(row => pickedFormats.Contains(row.Id) && row.Status == CatalogStatus.Verified)
            .ToDictionaryAsync(row => row.Id, ct);

        // Line edits invalidate ledger rows derived from lines. Printed evidence stays intact, and so do standalone
        // printed adjustments (a discount or rounding not attached to a line): the line editor cannot recreate them.
        var derived = db.EconomicComponents.Where(row => row.DraftId == draft.Id &&
            (row.LineVersionId != null || row.ParentComponentId != null));
        await db.EconomicEvidence.Where(row => row.SnapshotId == draft.Id && !row.IsPublished &&
            derived.Any(component => component.Id == row.ComponentId)).ExecuteDeleteAsync(ct);
        await derived.ExecuteDeleteAsync(ct);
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
            // The identity assigned by the routing step was computed for the old text: an edited description discards it
            // (a manual identity is kept), and the review drops the suggestions computed for that text.
            var identityKept = prior is null || prior.ResolutionSource is ValueOrigin.Manual ||
                               string.Equals(ReceiptLineText.Display(prior), data.Description, StringComparison.Ordinal);
            Guid? productId = identityKept ? prior?.ProductId : null;
            Guid? formatId = identityKept ? prior?.FormatId : null;
            var proposalId = identityKept ? prior?.ProposalId : null;
            var source = identityKept ? prior?.ResolutionSource ?? ValueOrigin.Unknown : ValueOrigin.Unknown;
            var netQuantity = identityKept ? prior?.FormatNetQuantity : null;
            var netUnit = identityKept ? prior?.FormatNetUnit : null;
            if (data.ResolutionChange == true)
            {
                // An explicit owner choice: only a verified product and one of its verified formats can be assigned.
                ProductFormat? format = null;
                if (data.ProductId is { } picked && (!verifiedProducts.Contains(picked) ||
                    data.FormatId is { } pickedFormat && !(verifiedFormats.TryGetValue(pickedFormat, out format) && format.ProductId == picked)))
                {
                    throw new ReceiptApiException(422, "invalid_product_link");
                }
                if (data.ProductId != productId) proposalId = null;
                productId = data.ProductId;
                formatId = data.FormatId;
                source = productId.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown;
                netQuantity = format?.NetQuantity;
                netUnit = format?.NetUnit;
            }
            var keepsPrintedPrice =prior is not null && !prior.ManualUnitPrice.HasValue && unitPrice == prior.PrintedUnitPrice;
            var keepsPrintedAmount = prior is not null && !prior.ManualLineAmount.HasValue && lineAmount == prior.PrintedAmount;
            db.ReceiptLineVersions.Add(new ReceiptLineVersion
            {
                Id = prior?.Id ?? Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId,
                SnapshotId = draft.Id, LineIdentityId = identity, Sequence = sequence, Kind = Enum.Parse<ReceiptLineKind>(data.Kind!),
                RawText = prior?.RawText, ManualDescription = data.Description, ManualSourceFragmentId = fragment.Id,
                PrintedCode = prior?.PrintedCode, ProductId = productId, FormatId = formatId,
                // A proposal link describes the line's old text too: it goes with the identity when the description changes.
                ProposalId = proposalId, ResolutionSource = source,
                FormatNetQuantity = netQuantity, FormatNetUnit = netUnit,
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

    // The editable description is one line; printed lines of a multi-fragment item stay intact in RawText.
    public static ReceiptLineView View(ReceiptLineVersion line)
        => new(line.LineIdentityId, line.Id, line.Sequence, line.Kind.ToString(),
            line.ManualDescription ?? (line.RawText is { } raw ? string.Join(' ', raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) : null),
            line.RawText, ReceiptInput.Format(line.Quantity, 6), line.SaleUnit,
            ReceiptInput.Format(line.ManualUnitPrice ?? line.PrintedUnitPrice ?? line.ComputedUnitPrice, 4),
            ReceiptInput.Format(line.ManualLineAmount ?? line.PrintedAmount, 2),
            line.QuantitySource.ToString(), line.UnitPriceSource.ToString(), line.ManualSourceFragmentId,
            line.ProductId, line.FormatId, line.ResolutionSource.ToString());
}
