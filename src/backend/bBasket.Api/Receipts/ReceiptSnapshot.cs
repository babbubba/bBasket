using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal sealed record ReceiptSnapshot(RawPrintedFragment[] Fragments, ReceiptLineVersion[] Lines,
    ReceiptEconomicComponent[] Components, EconomicEvidence[] Evidence, ReceiptPayment[] Payments)
{
    internal static async Task<ReceiptSnapshot> ReadAsync(BasketDbContext db, Guid receiptId, Guid snapshotId,
        bool published, CancellationToken ct)
    {
        var fragments = await db.RawPrintedFragments.AsNoTracking().Where(row =>
                row.ReceiptId == receiptId && row.SnapshotId == snapshotId && row.IsPublished == published)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row =>
                row.ReceiptId == receiptId && row.SnapshotId == snapshotId && row.IsPublished == published)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        var components = await db.EconomicComponents.AsNoTracking().Where(row =>
                row.ReceiptId == receiptId && row.SnapshotId == snapshotId && row.IsPublished == published).ToArrayAsync(ct);
        var evidence = await db.EconomicEvidence.AsNoTracking().Where(row =>
                row.ReceiptId == receiptId && row.SnapshotId == snapshotId && row.IsPublished == published)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        var payments = await db.ReceiptPayments.AsNoTracking().Where(row =>
                row.ReceiptId == receiptId && row.SnapshotId == snapshotId && row.IsPublished == published)
            .OrderBy(row => row.Id).ToArrayAsync(ct);
        return new ReceiptSnapshot(fragments, lines, components, evidence, payments);
    }

    internal ReceiptSnapshot WithManualComponents(ReceiptDraft draft)
    {
        var explicitSources = Fragments.Where(row => row.Origin == FragmentOrigin.Manual).Select(row => row.Id).ToHashSet();
        var componentLines = Components.Select(row => row.LineVersionId).ToHashSet();
        var inferred = Lines.Where(row => row.ManualSourceFragmentId is { } id && explicitSources.Contains(id) &&
            !componentLines.Contains(row.Id)).Select(row =>
        {
            var kind = row.Kind switch
            {
                ReceiptLineKind.Product => EconomicComponentKind.Base,
                ReceiptLineKind.Service => EconomicComponentKind.Service,
                ReceiptLineKind.Deposit => EconomicComponentKind.Deposit,
                ReceiptLineKind.Return => EconomicComponentKind.Return,
                _ => EconomicComponentKind.Unknown
            };

            var amount = row.ManualLineAmount ?? row.PrintedAmount;
            return new ReceiptEconomicComponent
            {
                Id = row.Id, WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId,
                SnapshotId = draft.Id, PrimarySourceFragmentId = row.ManualSourceFragmentId!.Value, LineVersionId = row.Id,
                EventKey = $"manual:{row.LineIdentityId:N}", Kind = kind, SignedAmount = amount,
                Inclusion = kind != EconomicComponentKind.Unknown && amount.HasValue
                    ? EconomicInclusion.Counted : EconomicInclusion.Unknown
            };
        });
        return this with { Components = Components.Concat(inferred).ToArray() };
    }

    internal bool HasManualCoverage()
    {
        var manual = Fragments.Where(row => row.Origin == FragmentOrigin.Manual).Select(row => row.Id).ToHashSet();
        return Lines.Length > 0 && manual.Count == Fragments.Length &&
            Lines.All(row => row.ManualSourceFragmentId is { } id && manual.Contains(id));
    }

    internal ReceiptLedgerResult Evaluate(ReceiptDraft draft, bool coverageComplete, bool duplicatePending, bool paymentsComplete)
    {
        var evidence = Evidence.ToLookup(row => row.ComponentId);
        var fragments = Fragments.ToDictionary(row => row.Id);
        // Grouped printed lines may carry the amount on a separate informational row. Keep that row
        // as the primary source so the ledger can detect reuse of the same printed amount.
        var groupedAmounts = Components.Where(row => row.LineVersionId.HasValue &&
            fragments.GetValueOrDefault(row.PrimarySourceFragmentId) is { Origin: FragmentOrigin.Printed, Kind: FragmentKind.Informational } &&
            evidence[row.Id].Any(item => IsPrintedLineEvidence(fragments.GetValueOrDefault(item.FragmentId), row.Kind)))
            .Select(row => row.PrimarySourceFragmentId).ToHashSet();
        var input = new ReceiptLedgerInput(draft.PurchaseDate, draft.Currency, draft.DeclaredTotal,
            Fragments.Select(row => new LedgerFragment(row.Id, row.Kind switch
            {
                FragmentKind.Informational when !groupedAmounts.Contains(row.Id) => LedgerFragmentKind.Informational,
                FragmentKind.Payment => LedgerFragmentKind.Payment,
                FragmentKind.Unknown => LedgerFragmentKind.Unknown,
                _ => LedgerFragmentKind.Economic
            })).ToArray(),
            Lines.Select(row => new LedgerLine(row.Id, Enum.Parse<LedgerLineKind>(row.Kind.ToString()), row.Quantity,
                row.ManualUnitPrice ?? row.PrintedUnitPrice ?? row.ComputedUnitPrice, row.ManualLineAmount ?? row.PrintedAmount)).ToArray(),
            Components.Select(row => new LedgerComponent(row.Id, row.EventKey, row.PrimarySourceFragmentId,
                Enum.Parse<LedgerComponentKind>(row.Kind.ToString()), Enum.Parse<LedgerInclusion>(row.Inclusion.ToString()),
                row.SignedAmount, row.LineVersionId, row.ParentComponentId, row.Reason,
                evidence[row.Id].Where(item => item.FragmentId != row.PrimarySourceFragmentId)
                    .Select(item => item.FragmentId).ToArray(), row.SourceAllocation)).ToArray(),
            Payments.Select(row => new LedgerPayment(row.AppliedAmount, row.Tendered, row.Change, row.Id)).ToArray(),
            coverageComplete, duplicatePending, paymentsComplete);
        return ReceiptLedger.Evaluate(input);
    }

    private static bool IsPrintedLineEvidence(RawPrintedFragment? fragment, EconomicComponentKind component)
        => fragment?.Origin == FragmentOrigin.Printed && (fragment.Kind, component) is
            (FragmentKind.Product, EconomicComponentKind.Base) or (FragmentKind.Service, EconomicComponentKind.Service) or
            (FragmentKind.Deposit, EconomicComponentKind.Deposit) or (FragmentKind.Return, EconomicComponentKind.Return);

    /// <summary>Copies immutable content or a working baseline with remapped snapshot-local keys.</summary>
    internal ReceiptLineVersion[] CopyTo(BasketDbContext db, Guid snapshotId, bool published,
        IReadOnlyDictionary<Guid, LedgerLineAmounts>? evaluated = null)
    {
        var fragments = Fragments.ToDictionary(row => row.Id, _ => Guid.NewGuid());
        var lines = Lines.ToDictionary(row => row.Id, _ => Guid.NewGuid());
        var components = Components.ToDictionary(row => row.Id, _ => Guid.NewGuid());
        foreach (var row in Fragments)
        {
            db.RawPrintedFragments.Add(new RawPrintedFragment
            {
                Id = fragments[row.Id], WorkspaceId = row.WorkspaceId, ReceiptId = row.ReceiptId, SnapshotId = snapshotId,
                IsPublished = published, Origin = row.Origin, PageIndex = row.PageIndex, SegmentIndex = row.SegmentIndex,
                Sequence = row.Sequence, RawText = row.RawText, Kind = row.Kind
            });
        }

        var copiedLines = Lines.Select(row => new ReceiptLineVersion
        {
            Id = lines[row.Id], WorkspaceId = row.WorkspaceId, ReceiptId = row.ReceiptId, SnapshotId = snapshotId,
            IsPublished = published, LineIdentityId = row.LineIdentityId, Sequence = row.Sequence,
            RawText = row.RawText, ManualDescription = row.ManualDescription,
            ManualSourceFragmentId = Remap(fragments, row.ManualSourceFragmentId), ManualUnitPrice = row.ManualUnitPrice,
            ManualLineAmount = row.ManualLineAmount, Kind = row.Kind, PrintedCode = row.PrintedCode, ProductId = row.ProductId,
            FormatId = row.FormatId, ProposalId = row.ProposalId, Quantity = row.Quantity, SaleUnit = row.SaleUnit, PrintedUnitPrice = row.PrintedUnitPrice,
            ComputedUnitPrice = row.ComputedUnitPrice, PrintedAmount = row.PrintedAmount,
            NetAmount = evaluated is null ? row.NetAmount : evaluated[row.Id].NetAmount, VatRate = row.VatRate,
            QuantitySource = row.QuantitySource, UnitPriceSource = row.UnitPriceSource,
            FormatNetQuantity = row.FormatNetQuantity, FormatNetUnit = row.FormatNetUnit, ResolutionSource = row.ResolutionSource,
            // ADR-36: the association (and an owner attestation) travels with the line into the revision and back into a revision draft.
            AmountAssociation = row.AmountAssociation
        }).ToArray();
        db.ReceiptLineVersions.AddRange(copiedLines);

        foreach (var row in Components)
        {
            db.EconomicComponents.Add(new ReceiptEconomicComponent
            {
                Id = components[row.Id], WorkspaceId = row.WorkspaceId, ReceiptId = row.ReceiptId, SnapshotId = snapshotId,
                IsPublished = published, PrimarySourceFragmentId = fragments[row.PrimarySourceFragmentId],
                SourceAllocation = row.SourceAllocation, LineVersionId = Remap(lines, row.LineVersionId), EventKey = row.EventKey,
                Kind = row.Kind, SignedAmount = row.SignedAmount, Inclusion = row.Inclusion,
                ParentComponentId = Remap(components, row.ParentComponentId), Attribution = row.Attribution, Reason = row.Reason
            });
        }
        foreach (var row in Evidence)
        {
            db.EconomicEvidence.Add(new EconomicEvidence
            {
                WorkspaceId = row.WorkspaceId, ReceiptId = row.ReceiptId, SnapshotId = snapshotId,
                IsPublished = published, ComponentId = components[row.ComponentId], Sequence = row.Sequence,
                FragmentId = fragments[row.FragmentId]
            });
        }
        foreach (var row in Payments)
        {
            db.ReceiptPayments.Add(new ReceiptPayment
            {
                Id = Guid.NewGuid(), WorkspaceId = row.WorkspaceId, ReceiptId = row.ReceiptId, SnapshotId = snapshotId,
                IsPublished = published, Kind = row.Kind, AppliedAmount = row.AppliedAmount,
                Tendered = row.Tendered, Change = row.Change
            });
        }
        return copiedLines;
    }

    private static Guid? Remap(Dictionary<Guid, Guid> ids, Guid? id) => id is { } value ? ids[value] : null;
}
