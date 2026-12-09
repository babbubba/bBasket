using System.Globalization;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Visual links between an article and the printed rows that belong to it but are not part of its own evidence (GEO-G3,
/// contract B): the discount printed right after it, the quantity detail printed right under it. Visual evidence only: a link
/// never changes an amount, a ledger component, an association, an anomaly or the assembler's decisions; it is derived from the
/// assembled segment after the fact and is read by the review UI to highlight the rows together.
/// <para>
/// The rule (<see cref="Version"/>) is deterministic and conservative: it walks the fragments of one assembled segment in print
/// order (<see cref="AiReceiptFragment.Order"/>) and emits a link only when nothing else can explain the row. Anything ambiguous
/// emits nothing.
/// </para>
/// <list type="bullet">
/// <item><b>QuantityDetail.</b> A fragment whose whole text is a quantity detail (<c>n. 6 × 0,23</c>, <c>2 x 0,89</c>,
/// <c>1,234 kg x 2,49 €/kg</c>, optionally followed by its total), cited by no event, printed immediately after a fragment
/// cited only by one purchase line (Product, Service, Deposit, Return) whose printed amount equals quantity × unit price
/// rounded to the cent (and its printed total, when the detail prints one). A detail the line already cites is part of the line's
/// own evidence and needs no link.</item>
/// <item><b>Discount.</b> An accepted Discount adjustment with a negative amount whose fragments are cited by it alone and are
/// contiguous in print order. Walking back from its first fragment, only fragments of one article are allowed (its annotation
/// rows and its quantity detail linked above) until a fragment cited only by that article's line (Product, Service, Deposit).
/// That line must print a positive amount not smaller than the discount. Any other fragment on the way (another article,
/// another adjustment, a payment, an uncited row such as a subtotal), the start of the segment, a fragment cited by two events,
/// or an adjustment that names a different line stops the walk: no link.</item>
/// </list>
/// The fragment ids of a link are local to the segment; the mapper resolves them to printed fragments and line identities.
/// </summary>
public static class ReceiptLineLinkRule
{
    public const string Version = "links-v1";
    public const string Discount = "Discount";
    public const string QuantityDetail = "QuantityDetail";

    /// <summary>A link of the line with wire <paramref name="LineSequence"/> to the printed fragments <paramref name="FragmentIds"/>.</summary>
    public sealed record LocalLink(int LineSequence, IReadOnlyList<string> FragmentIds, string Kind);

    // The whole fragment is a quantity detail: optional "n."/"nr." prefix, quantity with optional unit, x/×/*, unit price with
    // optional currency and "/unit", optional printed total. A row that starts with a word (a description) never matches.
    private static readonly Regex DetailPattern = new(
        @"^\s*(?:nr?\.?\s*)?(?<q>[0-9]+(?:[.,][0-9]+)?)\s*(?:(?:kg|gr|g|pz|lt|l)\.?\s*)?[x×*]\s*(?:(?:€|eur)\s*)?(?<u>[0-9]+(?:[.,][0-9]+)?)\s*(?:€|eur)?\s*(?:/\s*(?:kg|gr|g|pz|lt|l)\.?\s*)?(?:(?:€|eur)\s*)?(?:(?<t>[0-9]+(?:[.,][0-9]+)?)\s*(?:€|eur)?)?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> DetailLineKinds = new(["Product", "Service", "Deposit", "Return"], StringComparer.Ordinal);
    private static readonly HashSet<string> DiscountLineKinds = new(["Product", "Service", "Deposit"], StringComparer.Ordinal);

    public static IReadOnlyList<LocalLink> Derive(AiReceiptExtraction value)
    {
        // Print order must be unambiguous: duplicated fragment ids or orders make "immediately after" meaningless.
        if (value.Fragments.Count == 0 || value.Fragments.DistinctBy(row => row.FragmentId).Count() != value.Fragments.Count ||
            value.Fragments.DistinctBy(row => row.Order).Count() != value.Fragments.Count)
            return [];
        var ordered = value.Fragments.OrderBy(row => row.Order).ToArray();
        var position = ordered.Select((row, index) => (row.FragmentId, index)).ToDictionary(row => row.FragmentId, row => row.index, StringComparer.Ordinal);
        // Lines named by a sequence used twice are not addressable.
        var lines = value.Lines.GroupBy(line => line.Sequence).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());

        // Who cites each fragment: L<seq> (line fragment), N<seq> (line annotation), A<index> (adjustment), P<index> (payment).
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Own(IEnumerable<string>? ids, string tag)
        {
            foreach (var id in ids ?? [])
            {
                if (!owners.TryGetValue(id, out var set)) owners[id] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(tag);
            }
        }
        foreach (var line in value.Lines)
        {
            Own(line.FragmentIds, $"L{line.Sequence}");
            Own(line.AnnotationFragmentIds, $"N{line.Sequence}");
        }
        for (var index = 0; index < value.Adjustments.Count; index++) Own(value.Adjustments[index].FragmentIds, $"A{index}");
        for (var index = 0; index < value.Payments.Count; index++) Own(value.Payments[index].FragmentIds, $"P{index}");
        string? SoleOwner(string id) => owners.TryGetValue(id, out var set) && set.Count == 1 ? set.First() : null;
        bool Cited(string id) => owners.ContainsKey(id);
        // The single line citing the fragment, when nothing else cites it.
        AiReceiptLine? SoleLine(string id) => SoleOwner(id) is ['L', .. var number] &&
            int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequence) &&
            lines.TryGetValue(sequence, out var line) ? line : null;

        var links = new List<LocalLink>();
        var detailOf = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var index = 1; index < ordered.Length; index++)
        {
            var row = ordered[index];
            if (Cited(row.FragmentId) || DetailPattern.Match(row.RawText ?? "") is not { Success: true } match) continue;
            if (SoleLine(ordered[index - 1].FragmentId) is not { } line || !DetailLineKinds.Contains(line.Kind)) continue;
            if (Number(match.Groups["q"].Value) is not { } quantity || quantity <= 0 || Number(match.Groups["u"].Value) is not { } unit ||
                Number(line.LineAmount) is not { } amount || amount == 0)
                continue;
            var computed = decimal.Round(quantity * unit, 2, MidpointRounding.AwayFromZero);
            if (computed != decimal.Abs(amount)) continue;
            if (match.Groups["t"].Success && Number(match.Groups["t"].Value) != computed) continue;
            // A line that printed its own quantity or unit price must agree with the detail.
            if (Number(line.Quantity) is { } own && own != quantity || Number(line.UnitPrice) is { } price && price != unit) continue;
            detailOf[row.FragmentId] = line.Sequence;
            links.Add(new LocalLink(line.Sequence, [row.FragmentId], QuantityDetail));
        }

        for (var adjustment = 0; adjustment < value.Adjustments.Count; adjustment++)
        {
            var item = value.Adjustments[adjustment];
            if (item.Kind != "Discount" || item.FragmentIds is not { Count: > 0 } || Number(item.Amount) is not { } discount || discount >= 0) continue;
            var tag = $"A{adjustment}";
            if (item.FragmentIds.Any(id => !position.ContainsKey(id) || SoleOwner(id) != tag)) continue;
            var first = item.FragmentIds.Min(id => position[id]);
            var last = item.FragmentIds.Max(id => position[id]);
            // Contiguous: nothing else printed between the discount's own fragments.
            if (Enumerable.Range(first, last - first + 1).Any(at => SoleOwner(ordered[at].FragmentId) != tag)) continue;

            AiReceiptLine? article = null;
            int? expected = null;
            for (var at = first - 1; at >= 0; at--)
            {
                var id = ordered[at].FragmentId;
                var owner = SoleOwner(id);
                int? belongs = owner is ['N', .. var annotated] && int.TryParse(annotated, NumberStyles.Integer, CultureInfo.InvariantCulture, out var noted)
                    ? noted : !Cited(id) && detailOf.TryGetValue(id, out var detailed) ? detailed : null;
                if (belongs is { } sequence)
                {
                    // An annotation or quantity detail of an article: keep walking, the article must be that one.
                    if (expected is { } known && known != sequence) break;
                    expected = sequence;
                    continue;
                }
                if (SoleLine(id) is { } found && (expected is null || expected == found.Sequence)) article = found;
                break;
            }
            if (article is null || !DiscountLineKinds.Contains(article.Kind)) continue;
            if (item.LineSequence is { } named && named != article.Sequence) continue;
            if (Number(article.LineAmount) is not { } price || price <= 0 || decimal.Abs(discount) > price) continue;
            links.Add(new LocalLink(article.Sequence, item.FragmentIds.OrderBy(id => position[id]).ToArray(), Discount));
        }
        return links;
    }

    /// <summary>
    /// The stored links as the review reads them now: only links of an article still in the draft, only the printed fragments
    /// that still exist; a linked draft line that no longer exists is dropped from the link (null). Null when nothing is left.
    /// </summary>
    public static ReceiptExtractionLineLink[]? Current(IReadOnlyList<ReceiptExtractionLineLink>? links, IReadOnlySet<Guid> currentLines,
        IReadOnlySet<Guid> printedIds)
    {
        if (links is null) return null;
        var current = links.Where(row => currentLines.Contains(row.LineIdentityId))
            .Select(row => row with
            {
                LinkedLineIdentityId = row.LinkedLineIdentityId is { } linked && currentLines.Contains(linked) ? linked : null,
                FragmentIds = row.FragmentIds.Where(printedIds.Contains).Distinct().ToArray()
            })
            .Where(row => row.FragmentIds.Count > 0).ToArray();
        return current.Length == 0 ? null : current;
    }

    private static decimal? Number(string? text)
        => text is not null && decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var number) ? number : null;
}
