using System.Globalization;
using System.Text.Json;
using bBasket.Api.Market;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class ReceiptDraftLines
{
    /// <summary>Per line working values of one save, before any row is written.</summary>
    private sealed class Planned(ReceiptLineInput data, Guid identity, ReceiptLineVersion? prior)
    {
        public ReceiptLineInput Data { get; } = data;
        public Guid Identity { get; } = identity;
        public ReceiptLineVersion? Prior { get; } = prior;
        public string? Description { get; set; } = data.Description;
        public Guid? ProductId { get; set; }
        public Guid? FormatId { get; set; }
        public Guid? ProposalId { get; set; }
        public ValueOrigin Source { get; set; } = ValueOrigin.Unknown;
        public decimal? NetQuantity { get; set; }
        public string? NetUnit { get; set; }
        /// <summary>The description differs from the one the owner saw (the previous display text): a real edit made in this save.</summary>
        public bool DescriptionChanged { get; set; }
        /// <summary>The owner changed this line in this save (description or product choice): it is never a propagation target.</summary>
        public bool Touched => DescriptionChanged || Data.ResolutionChange == true;
    }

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

        // Pass 1: what each line becomes, from the owner's input only.
        var plan = new List<Planned>(input.Length);
        foreach (var data in input)
        {
            var identity = data.LineIdentityId ?? Guid.NewGuid();
            previous.TryGetValue(identity, out var prior);
            var item = new Planned(data, identity, prior);
            if (prior is not null)
                item.DescriptionChanged = !string.Equals(data.Description?.Trim() ?? "", ReceiptLineText.Display(prior)?.Trim() ?? "", StringComparison.Ordinal);
            // The identity assigned by the routing step (or a proposal link) belongs to the line's identity text, not to its price or
            // to the economic tail of the description: it is kept while the identity hash is unchanged, and an explicit owner
            // choice is kept whatever the text. A real change of product text (Zero to Light) discards it.
            var identityKept = prior is null || prior.ResolutionSource is ValueOrigin.Manual || !IdentityChanged(prior, data.Description);
            item.ProductId = identityKept ? prior?.ProductId : null;
            item.FormatId = identityKept ? prior?.FormatId : null;
            item.ProposalId = identityKept ? prior?.ProposalId : null;
            item.Source = identityKept ? prior?.ResolutionSource ?? ValueOrigin.Unknown : ValueOrigin.Unknown;
            item.NetQuantity = identityKept ? prior?.FormatNetQuantity : null;
            item.NetUnit = identityKept ? prior?.FormatNetUnit : null;
            if (data.ResolutionChange == true)
            {
                // An explicit owner choice: only a verified product and one of its verified formats can be assigned.
                ProductFormat? format = null;
                if (data.ProductId is { } picked && (!verifiedProducts.Contains(picked) ||
                    data.FormatId is { } pickedFormat && !(verifiedFormats.TryGetValue(pickedFormat, out format) && format.ProductId == picked)))
                {
                    throw new ReceiptApiException(422, "invalid_product_link");
                }
                if (data.ProductId != item.ProductId) item.ProposalId = null;
                item.ProductId = data.ProductId;
                item.FormatId = data.FormatId;
                item.Source = item.ProductId.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown;
                item.NetQuantity = format?.NetQuantity;
                item.NetUnit = format?.NetUnit;
            }
            plan.Add(item);
        }

        // Pass 2: an edited description reaches the equivalent occurrences of the same printed article.
        Propagate(plan);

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

        for (var sequence = 0; sequence < plan.Count; sequence++)
        {
            var item = plan[sequence];
            var data = item.Data;
            var prior = item.Prior;
            if (prior is null)
            {
                db.ReceiptLineIdentities.Add(new ReceiptLineIdentity
                    { Id = item.Identity, WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, CreatedAt = now });
            }

            var fragment = new RawPrintedFragment
            {
                Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, SnapshotId = draft.Id,
                Origin = FragmentOrigin.Manual, Sequence = fragmentSequence++, RawText = item.Description,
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
                SnapshotId = draft.Id, LineIdentityId = item.Identity, Sequence = sequence, Kind = Enum.Parse<ReceiptLineKind>(data.Kind!),
                RawText = prior?.RawText, ManualDescription = item.Description, ManualSourceFragmentId = fragment.Id,
                PrintedCode = prior?.PrintedCode, ProductId = item.ProductId, FormatId = item.FormatId,
                // A proposal link describes the line's identity: it goes with the identity when the product text really changes.
                ProposalId = item.ProposalId, ResolutionSource = item.Source,
                FormatNetQuantity = item.NetQuantity, FormatNetUnit = item.NetUnit,
                Quantity = quantity, SaleUnit = data.SaleUnit,
                QuantitySource = prior is not null && quantity == prior.Quantity && data.SaleUnit == prior.SaleUnit
                    ? prior.QuantitySource : quantity.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown,
                PrintedUnitPrice = prior?.PrintedUnitPrice, ManualUnitPrice = keepsPrintedPrice ? null : unitPrice,
                UnitPriceSource = keepsPrintedPrice ? prior!.UnitPriceSource : unitPrice.HasValue ? ValueOrigin.Manual : ValueOrigin.Unknown,
                PrintedAmount = prior?.PrintedAmount, ManualLineAmount = keepsPrintedAmount ? null : lineAmount,
                VatRate = prior?.VatRate,
                // ADR-36: only a real change of the shown amount makes it Manual; a plain re-save keeps the association, and clearing
                // the amount takes the owner's word away from the extracted amount the line falls back to.
                AmountAssociation = LineAmountAssociations.AfterOwnerSave(
                    prior is null ? null : ReceiptAmountAttestation.AssociationOf(prior),
                    prior?.ManualLineAmount ?? prior?.PrintedAmount, lineAmount, prior?.PrintedAmount)
            });
        }
    }

    /// <summary>True when the new description changes the identity of the line (<c>line-id-v1</c>), not only its price tail or case.</summary>
    private static bool IdentityChanged(ReceiptLineVersion prior, string? description)
    {
        var edited = new ReceiptLineVersion { RawText = prior.RawText, ManualDescription = description, PrintedCode = prior.PrintedCode,
            PrintedAmount = prior.PrintedAmount, PrintedUnitPrice = prior.PrintedUnitPrice, ManualLineAmount = prior.ManualLineAmount,
            ManualUnitPrice = prior.ManualUnitPrice, VatRate = prior.VatRate };
        return ReceiptLineText.IdentityHash(edited) != ReceiptLineText.IdentityHash(prior);
    }

    /// <summary>
    /// The source is a line whose description changed in this save. Destinations are the other lines with the same occurrence key
    /// (cleaned printed text, printed code and kind; never a generic text) that the owner did not touch, never edited and that do
    /// not carry another verified product or proposal. Only the description and the product/format/proposal link travel: never
    /// amounts, quantities, discounts, VAT, evidence or anomalies. Two sources of one key with different texts, or a source
    /// without a unique link, propagate nothing (the review offers "apply to N similar lines").
    /// </summary>
    private static void Propagate(List<Planned> plan)
    {
        var sources = plan.Where(item => item.Prior is not null && item.DescriptionChanged)
            .Select(item => (Item: item, Key: ReceiptLineText.OccurrenceKey(item.Prior!))).Where(row => row.Key is not null)
            .GroupBy(row => row.Key!);
        foreach (var group in sources)
        {
            var texts = group.Select(row => row.Item.Description?.Trim()).Distinct(StringComparer.Ordinal).ToArray();
            var links = group.Select(row => (row.Item.ProductId, row.Item.FormatId, row.Item.ProposalId)).Distinct().ToArray();
            if (texts.Length != 1 || links.Length != 1 || texts[0] is not { Length: > 0 }) continue;
            var source = group.First().Item;
            foreach (var target in plan)
            {
                if (target.Prior is not { } prior || target.Touched || ReferenceEquals(target, source) ||
                    ReceiptLineText.IsEdited(prior) || ReceiptLineText.OccurrenceKey(prior) != group.Key) continue;
                if (prior.ProductId is { } existing && existing != source.ProductId ||
                    prior.ProposalId is { } proposal && proposal != source.ProposalId) continue;
                target.Description = source.Description;
                if (source.ProductId is not null && prior.ProductId is null)
                {
                    target.ProductId = source.ProductId;
                    target.FormatId = source.FormatId;
                    target.NetQuantity = source.NetQuantity;
                    target.NetUnit = source.NetUnit;
                    target.Source = source.Source;
                }
                if (source.ProposalId is not null && prior.ProposalId is null) target.ProposalId = source.ProposalId;
            }
        }
    }

    // ---- Views ----------------------------------------------------------------------------------------------------------

    /// <summary>Names and proposal states the draft view needs next to the lines (loaded once per view).</summary>
    internal sealed class ViewContext
    {
        public Dictionary<Guid, string> ProductNames { get; init; } = [];
        public Dictionary<Guid, (Guid BundleId, ProposalStatus Status)> Proposals { get; init; } = [];
        public Dictionary<Guid, ReceiptLineResolution> Resolution { get; init; } = [];
        /// <summary>Deploy option PricePublication:TrustExtractedAmounts; false (the default) is the fail-closed mode.</summary>
        public bool ExtractedAmountsTrusted { get; init; }
        /// <summary>Line versions whose net does not rest on their own amount alone (<see cref="DiscountFacts.AdjustedLines"/>).</summary>
        public HashSet<Guid> AdjustedLines { get; init; } = [];
    }

    private sealed record ResolutionOnly(ReceiptResolutionReview? Resolution);

    public static async Task<ViewContext> LoadContextAsync(BasketDbContext db, Guid draftId, IReadOnlyList<ReceiptLineVersion> lines,
        bool extractedAmountsTrusted, CancellationToken ct)
    {
        var productIds = lines.Where(row => row.ProductId.HasValue).Select(row => row.ProductId!.Value).Distinct().ToArray();
        var names = productIds.Length == 0 ? [] : await db.CommercialProducts.AsNoTracking()
            .Where(row => productIds.Contains(row.Id) && row.Status == CatalogStatus.Verified)
            .ToDictionaryAsync(row => row.Id, row => row.CanonicalName, ct);
        var proposalIds = lines.Where(row => row.ProposalId.HasValue).Select(row => row.ProposalId!.Value).Distinct().ToArray();
        var proposals = proposalIds.Length == 0 ? [] : (await db.CatalogProposals.AsNoTracking().Where(row => proposalIds.Contains(row.Id))
            .Select(row => new { row.Id, row.BundleId, row.Status }).ToArrayAsync(ct)).ToDictionary(row => row.Id, row => (row.BundleId, row.Status));
        // The AI name lives in the resolution of the current extraction: read only when some line could still show it.
        var resolution = new Dictionary<Guid, ReceiptLineResolution>();
        if (lines.Any(row => !row.ProductId.HasValue && !ReceiptLineText.IsEdited(row)))
        {
            var json = await db.ReceiptDraftExtractions.AsNoTracking().Where(row => row.DraftId == draftId)
                .OrderByDescending(row => row.AppliedDraftVersion).Select(row => row.ReviewJson).FirstOrDefaultAsync(ct);
            if (json is not null && JsonSerializer.Deserialize<ResolutionOnly>(json, JsonSerializerOptions.Web)?.Resolution is { } review)
                foreach (var entry in review.Lines) resolution[entry.LineIdentityId] = entry;
        }
        // Only the suspended mode reads the discounts (held lines); the trusted mode keeps the eligibility-v2 view unchanged.
        var adjusted = extractedAmountsTrusted || lines.Count == 0 ? [] : DiscountFacts.AdjustedLines(
            await DiscountFacts.DraftComponentsAsync(db.EconomicComponents, lines[0].ReceiptId, draftId, ct));
        return new ViewContext { ProductNames = names, Proposals = proposals, Resolution = resolution, ExtractedAmountsTrusted = extractedAmountsTrusted,
            AdjustedLines = adjusted };
    }

    // The editable description is one line; printed lines of a multi-fragment item stay intact in RawText.
    public static ReceiptLineView View(ReceiptLineVersion line, bool extractedAmountsTrusted, HashSet<Guid> adjustedLines)
        => View(line, new ViewContext { ExtractedAmountsTrusted = extractedAmountsTrusted, AdjustedLines = adjustedLines });

    /// <summary>
    /// What the attestation of a line would make shared, from the same line values the price projection reads: the shown amount
    /// (no line discount nor other component can apply, see <see cref="ReceiptAmountAttestation.HeldForAdjustment"/>), the quantity only when its source is
    /// known (otherwise the price stays private) and the sale unit. Present only while the line waits for the owner's word.
    /// </summary>
    private static ReceiptLineSharedPriceView? SharedPrice(ReceiptLineVersion line, bool available)
        => available && ReceiptInput.Format(line.ManualLineAmount ?? line.PrintedAmount, 2) is { } amount
            ? new ReceiptLineSharedPriceView(amount, line.QuantitySource == ValueOrigin.Unknown || line.Quantity is not { } quantity ? null
                : quantity.ToString("0.######", CultureInfo.InvariantCulture), line.SaleUnit)
            : null;

    public static ReceiptLineView View(ReceiptLineVersion line, ViewContext context)
    {
        var printed = ReceiptLineText.PrintedDescription(line);
        var edited = ReceiptLineText.IsEdited(line);
        var description = ReceiptLineText.Display(line);
        string? name;
        string source;
        if (edited) (name, source) = (line.ManualDescription, "Manual");
        else if (line.ProductId is { } product && context.ProductNames.TryGetValue(product, out var canonical)) (name, source) = (canonical, "Catalog");
        else if (context.Resolution.TryGetValue(line.LineIdentityId, out var entry) && ReceiptLineText.Matches(entry, line) &&
                 entry.Proposal?.Name is { Length: > 0 } suggested) (name, source) = (suggested, "Ai");
        else if (printed is not null) (name, source) = (printed, "Printed");
        else (name, source) = (description, "Raw");
        var proposal = line.ProposalId is { } id && context.Proposals.TryGetValue(id, out var found) ? found : ((Guid BundleId, ProposalStatus Status)?)null;
        var adjusted = context.AdjustedLines.Contains(line.Id);
        var available = ReceiptAmountAttestation.Available(line, context.ExtractedAmountsTrusted, adjusted);
        return new ReceiptLineView(line.LineIdentityId, line.Id, line.Sequence, line.Kind.ToString(), description,
            line.RawText, ReceiptInput.Format(line.Quantity, 6), line.SaleUnit,
            ReceiptInput.Format(line.ManualUnitPrice ?? line.PrintedUnitPrice ?? line.ComputedUnitPrice, 4),
            ReceiptInput.Format(line.ManualLineAmount ?? line.PrintedAmount, 2),
            line.QuantitySource.ToString(), line.UnitPriceSource.ToString(), line.ManualSourceFragmentId,
            line.ProductId, line.FormatId, line.ResolutionSource.ToString(),
            printed, name, source, edited, ReceiptLineText.OccurrenceKey(line), line.ProposalId, proposal?.BundleId, proposal?.Status.ToString(),
            ReceiptAmountAttestation.AssociationOf(line).ToString(), available,
            ReceiptAmountAttestation.HeldForAdjustment(line, context.ExtractedAmountsTrusted, adjusted), SharedPrice(line, available));
    }
}
