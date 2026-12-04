using System.Globalization;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

internal static class ReceiptExtractionWireMapper
{
    public static AiResult<AiReceiptExtraction> ToCheckpoint(AiResult<AiReceiptWireExtraction> result)
        => result.Value is { } value ? AiResult<AiReceiptExtraction>.Success(ToCheckpoint(value))
            : AiResult<AiReceiptExtraction>.Fail(result.Failure!);

    internal static AiReceiptExtraction ToCheckpoint(AiReceiptWireExtraction value)
    {
        var sources = value.Fragments.GroupBy(row => row.FragmentId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        var kinds = DeriveKinds(value, sources);
        var merchant = value.Merchant;
        var document = value.Document;

        return new AiReceiptExtraction(
            new AiReceiptMerchant(merchant.ChainName, merchant.LegalName, merchant.VatNumber, merchant.StoreAddress,
                merchant.StoreCode, MerchantEvidence(merchant, sources)),
            new AiReceiptDocument(document.LocalDate, document.LocalTime, document.Timezone, document.Number, document.Currency,
                document.Total, document.TaxTotal, DocumentEvidence(document, sources)),
            value.Coverage,
            // Canonical-evidence fields (ADR-36) are carried as they are: null stays null, so unchanged fragments and lines keep
            // the checkpoint shape they had before.
            value.Fragments.Select(row => new AiReceiptFragment(row.FragmentId, row.PageIndex, row.SegmentId, row.Order, row.RawText,
                kinds.GetValueOrDefault(row.FragmentId, "Unknown"), row.Bbox, row.BoxQuality, row.Role, row.Cells, row.TranscriberText,
                row.RawBbox, row.Provenance, row.Conflicts)).ToArray(),
            value.Lines.Select(row => new AiReceiptLine(row.Sequence, row.RawText, row.Kind, row.Quantity, row.QuantitySource,
                row.SaleUnit, row.UnitPrice, row.UnitPriceSource, row.LineAmount, row.VatRate?.ToString("0.####", CultureInfo.InvariantCulture),
                row.PrintedProductCode, row.PageIndex, row.FragmentIds, [], row.AnnotationFragmentIds, row.AmountAssociation)).ToArray(),
            value.Adjustments.Select(row => new AiReceiptAdjustment(row.FragmentIds, row.RawText, row.LineSequence,
                row.Amount, row.Kind, row.Inclusion, row.PromotionKind, [])).ToArray(),
            value.Payments.Select(row => new AiReceiptPayment(row.FragmentIds, row.Method, row.Amount, row.Tendered,
                row.Change, row.RawText, [])).ToArray(),
            value.Warnings, value.Anomalies, value.SpatialRule);
    }

    private static Dictionary<string, string> DeriveKinds(AiReceiptWireExtraction value,
        Dictionary<string, AiReceiptWireFragment> sources)
    {
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in value.Lines)
        {
            if (line.Kind is not ("Product" or "Service" or "Deposit" or "Return") || !HasSources(line.FragmentIds)) continue;
            foreach (var id in line.FragmentIds)
                kinds.TryAdd(id, line.Kind);
        }

        // An annotation row (promotion label, offer text) carries no amount of its own.
        foreach (var line in value.Lines)
            foreach (var id in line.AnnotationFragmentIds ?? [])
                if (sources.ContainsKey(id)) kinds.TryAdd(id, "Informational");

        // A fragment supporting a payment or adjustment cannot also supply the counted purchase amount.
        foreach (var adjustment in value.Adjustments)
            if (adjustment.Kind is "Discount" or "Rounding")
                SetFiscalKind(adjustment.FragmentIds, adjustment.Amount, adjustment.Kind);
        foreach (var payment in value.Payments)
            SetFiscalKind(payment.FragmentIds, payment.Amount, "Payment", payment.Tendered, payment.Change);
        return kinds;

        bool HasSources(IReadOnlyList<string> ids) => ids.Count > 0 && ids.All(sources.ContainsKey);

        void SetFiscalKind(IReadOnlyList<string> ids, string? amount, string kind, params string?[] related)
        {
            if (!HasSources(ids)) return;
            foreach (var id in ids)
            {
                if (ids.Count == 1 || related.Prepend(amount).Any(value =>
                        ReceiptExtractionMapper.SupportedNumber(value, sources[id].RawText).HasValue))
                    kinds[id] = kind;
            }
        }
    }

    private static AiEvidence[] MerchantEvidence(AiReceiptWireMerchant merchant, Dictionary<string, AiReceiptWireFragment> sources)
    {
        (string Field, string? Claim)[] fields =
        [
            ("chainName", merchant.ChainName), ("legalName", merchant.LegalName), ("vatNumber", merchant.VatNumber),
            ("storeAddress", merchant.StoreAddress), ("storeCode", merchant.StoreCode)
        ];
        // A claim is printed text of one fragment, or of several joined by one space (an address on two rows): each cited
        // fragment that is the claim or part of it is evidence, in print order.
        return fields.SelectMany(field => merchant.Evidence.Select(id => sources.GetValueOrDefault(id))
                .Where(source => field.Claim is { Length: > 0 } claim && source is not null &&
                    (source.RawText.Contains(claim, StringComparison.Ordinal) || claim.Contains(source.RawText, StringComparison.Ordinal)))
                .Select(source => Exact("merchant", field.Field, source!)))
            .ToArray();
    }

    private static AiEvidence[] DocumentEvidence(AiReceiptWireDocument document, Dictionary<string, AiReceiptWireFragment> sources)
    {
        (string Field, string? Claim, string? Id)[] fields =
        [
            ("localDate", document.LocalDate, document.Evidence.LocalDate),
            ("total", document.Total, document.Evidence.Total),
            ("number", document.Number, document.Evidence.Number),
            ("localTime", document.LocalTime, document.Evidence.LocalTime),
            ("currency", document.Currency, document.Evidence.Currency ?? document.Evidence.Total)
        ];
        return fields.Where(field => field.Claim is not null && field.Id is not null && sources.ContainsKey(field.Id))
            .Select(field => Exact("document", field.Field, sources[field.Id!])).ToArray();
    }

    private static AiEvidence Exact(string section, string field, AiReceiptWireFragment source)
        => new($"{section}.{field}", source.PageIndex, source.RawText, source.Bbox, "Exact");
}
