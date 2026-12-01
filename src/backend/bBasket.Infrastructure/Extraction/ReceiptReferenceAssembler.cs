using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Deterministic half of receipt extraction. Printed lines become fragments (L IDs) and every printed date, time, serial,
/// currency, amount and rate becomes a candidate token (N IDs). The interpreter only assigns roles to those IDs; values are
/// always read here from the printed token, so a model can never rewrite a number. Each reference is validated on its own:
/// a bad reference drops that field or event, never the whole receipt, and anything dropped leaves coverage for review.
/// </summary>
internal static class ReceiptReferenceAssembler
{
    private static readonly Regex PrintedToken = new(
        """(?<date>\b[0-9]{1,2}[/.-][0-9]{1,2}[/.-][0-9]{2,4}\b)|(?<time>\b[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?\b)|(?<serial>\b[0-9]+[-/][0-9]+\b)|(?<currency>€|\b(?:EUR|EURO)\b)|(?<number>(?<![0-9.,])[+\-−]?(?:(?:[0-9]{1,3}(?:\.[0-9]{3})+,[0-9]{1,6})|(?:[0-9]+(?:[.,][0-9]{1,6})?))(?:[\-−]|\s*%)?(?![0-9.,]))""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly string[] DateFormats =
        ["d/M/yyyy", "d/M/yy", "d-M-yyyy", "d-M-yy", "d.M.yyyy", "d.M.yy"];
    private static readonly string[] TimeFormats = ["H:mm", "H:mm:ss"];
    private static readonly string[] Quantities = ["integer", "decimal", "money"];
    private const int MaxTokens = 2000;

    internal sealed record Fragment(string Id, int Order, string Text, AiBoundingBox? Bbox);
    internal sealed record Token(string Id, string FragmentId, string Printed, string Form, decimal? Value);
    internal sealed record Evidence(IReadOnlyDictionary<string, Fragment> Fragments, IReadOnlyDictionary<string, Token> Tokens,
        bool LayoutIncomplete);

    public static Evidence? Prepare(AiReceiptLayout layout)
    {
        var fragments = new Dictionary<string, Fragment>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, Token>(StringComparer.Ordinal);
        foreach (var line in layout.Lines)
        {
            var fragment = new Fragment($"L{fragments.Count + 1}", fragments.Count + 1, line.Text, line.Bbox);
            fragments.Add(fragment.Id, fragment);
            foreach (Match match in PrintedToken.Matches(line.Text))
            {
                var form = new[] { "date", "time", "serial", "currency", "number" }.First(name => match.Groups[name].Success);
                decimal? value = null;
                if (form == "number")
                {
                    if (ReadNumber(match.Value) is not { } number) continue;
                    (form, value) = number;
                }
                if (tokens.Count == MaxTokens) return null;
                var id = $"N{tokens.Count + 1}";
                tokens.Add(id, new Token(id, fragment.Id, match.Value, form, value));
            }
        }
        return new Evidence(fragments, tokens, layout.Incomplete);
    }

    public static string Prompt(Evidence evidence) => JsonSerializer.Serialize(evidence.Fragments.Values.Select(fragment => new
    {
        id = fragment.Id,
        text = fragment.Text,
        tokens = evidence.Tokens.Values.Where(token => token.FragmentId == fragment.Id)
            .Select(token => new { id = token.Id, printed = token.Printed, form = token.Form })
    }));

    public static AiReceiptWireExtraction Assemble(Evidence evidence, AiReceiptReferences answer, ReceiptSegmentGeometry geometry)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        var anomalies = new List<ReceiptAnomaly>();
        // Fragments accepted into a fact or event. Every printed amount must end up here or in an anomaly.
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var failure = "";
        var incomplete = evidence.LayoutIncomplete;
        // Fragments any fact or event of the answer cites explicitly: never borrowed by another event's widening.
        var citedByAnswer = answer.Facts.SelectMany(fact => fact.Refs).Concat(answer.Events.SelectMany(item => item.Refs))
            .Select(Canonical).ToHashSet(StringComparer.Ordinal);
        var facts = new Dictionary<string, (string[] Refs, Token? Token)>(StringComparer.Ordinal);
        foreach (var fact in answer.Facts)
        {
            var refs = Refs(fact.Refs);
            var token = fact.Kind is "Merchant" or "Address" ? null : Resolve(fact.Token, refs, fact.Kind switch
            {
                "Date" => ["date"], "Time" => ["time"], "Number" => ["serial", "integer"], "Currency" => ["currency"],
                "Total" => ["money"], _ => []
            });
            var reason = refs is null ? "InvalidFragmentReference"
                : fact.Kind is not ("Merchant" or "Address") && token is null ? failure : null;
            if (reason is null && !facts.TryAdd(fact.Kind, (refs!, token))) reason = "DuplicateFact";
            if (reason is null) covered.UnionWith(refs!);
            else
            {
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedField, fact.Kind, fact.Refs, [fact.Token], reason, fact.Kind == "Total");
            }
        }

        var lines = new List<AiReceiptWireLine>();
        var adjustments = new List<AiReceiptWireAdjustment>();
        var applied = new List<(string[] Refs, string Method, decimal Amount)>();
        (string[] Refs, decimal Amount)? tendered = null, change = null;
        foreach (var item in answer.Events)
        {
            var refs = item.Kind == "Info" ? Refs(item.Refs) : Widen(Refs(item.Refs), item.Amount, item.Quantity, item.UnitPrice, item.VatRate);
            // An informational amount line (subtotal, VAT breakdown, points) is acknowledged by reference only.
            if (item.Kind == "Info")
            {
                if (refs is not null) covered.UnionWith(refs);
                continue;
            }
            var amount = refs is null ? null : CitedAmount(item, refs) ?? Resolve(item.Amount, refs, ["money"]);
            if (refs is null || (amount is null && item.Kind != "Unknown"))
            {
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount],
                    refs is null ? "InvalidFragmentReference" : failure, true);
                continue;
            }
            var accepted = true;
            var text = string.Join('\n', refs.Select(id => evidence.Fragments[id].Text));
            switch (item.Kind)
            {
                case "Item" or "Service" or "Deposit" or "Return" or "Unknown":
                    if (item.Kind == "Unknown") incomplete = true;
                    var quantity = Optional(item, refs, "Quantity", item.Quantity, Quantities);
                    var unitPrice = Optional(item, refs, "UnitPrice", item.UnitPrice, Quantities);
                    var rate = Optional(item, refs, "VatRate", item.VatRate, ["rate"]);
                    // Quantity and unit price are kept only when they reproduce the printed line amount.
                    var consistent = quantity?.Value is { } q && q > 0 && unitPrice?.Value is { } u && u >= 0 && amount?.Value is { } a &&
                        decimal.Round(q * u, 2, MidpointRounding.AwayFromZero) == decimal.Abs(a);
                    lines.Add(new AiReceiptWireLine(lines.Count + 1, text, item.Kind == "Item" ? "Product" : item.Kind,
                        consistent ? Format(quantity!.Value) : null, consistent ? "Printed" : "Unknown", null,
                        consistent ? Format(unitPrice!.Value) : null, consistent ? "Printed" : "Unknown",
                        amount is null ? null : Format(amount.Value), rate?.Value is >= 0 and <= 100 ? rate.Value : null,
                        null, geometry.PageIndex, refs));
                    break;
                case "Discount" or "Rounding":
                    adjustments.Add(new AiReceiptWireAdjustment(refs, text, null, Format(amount!.Value), item.Kind, "Counted", "Unknown"));
                    break;
                case "AppliedPayment":
                    applied.Add((refs, item.Method ?? "Unknown", amount!.Value!.Value));
                    break;
                case "Tendered" when tendered is null:
                    tendered = (refs, amount!.Value!.Value);
                    break;
                case "Change" when change is null:
                    change = (refs, amount!.Value!.Value);
                    break;
                default:
                    accepted = false;
                    warnings.Add("DroppedReference");
                    Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount],
                        item.Kind is "Tendered" or "Change" ? "DuplicateEvent" : "UnsupportedEventKind", true);
                    break;
            }
            if (accepted) covered.UnionWith(refs);
        }

        var payments = applied.Select(payment => new AiReceiptWirePayment(payment.Refs, payment.Method, Format(payment.Amount), null, null,
            string.Join('\n', payment.Refs.Select(id => evidence.Fragments[id].Text)))).ToList();
        if (tendered is { } cash)
        {
            // Cash applied to the receipt is the printed tender less the printed change.
            var cashRefs = cash.Refs.Concat(change?.Refs ?? []).Distinct(StringComparer.Ordinal).ToArray();
            var index = payments.FindIndex(payment => payment.Method == "Cash");
            var appliedCash = cash.Amount - (change?.Amount ?? 0m);
            var record = new AiReceiptWirePayment(cashRefs, "Cash", Format(appliedCash), Format(cash.Amount),
                change is null ? null : Format(change.Value.Amount), string.Join('\n', cashRefs.Select(id => evidence.Fragments[id].Text)));
            if (index < 0) payments.Add(record);
            else payments[index] = record with
            {
                FragmentIds = payments[index].FragmentIds.Concat(cashRefs).Distinct(StringComparer.Ordinal).ToArray(),
                Amount = payments[index].Amount
            };
        }
        if (lines.Count == 0 && adjustments.Count == 0)
        {
            incomplete = true;
            warnings.Add("ManualReviewRequired");
        }

        // Coverage: a printed line carrying an amount that no accepted fact or event cites, and that no anomaly already
        // names, is an uncovered amount. A line only repeating an amount already settled (printed total, payment, tender,
        // change) adds no economic event; zero amounts are ignored. Informational lines are acknowledged as Info events.
        var settled = new HashSet<decimal>(applied.Select(payment => payment.Amount));
        if (facts.GetValueOrDefault("Total").Token?.Value is { } printedTotal) settled.Add(printedTotal);
        if (tendered is { } paidCash) settled.Add(paidCash.Amount);
        if (change is { } paidChange) settled.Add(paidChange.Amount);
        var named = anomalies.SelectMany(anomaly => anomaly.FragmentIds).ToHashSet(StringComparer.Ordinal);
        var moneyByFragment = evidence.Tokens.Values.Where(token => token.Form == "money" && token.Value is not null and not 0m)
            .ToLookup(token => token.FragmentId, StringComparer.Ordinal);
        foreach (var fragment in evidence.Fragments.Values)
        {
            if (covered.Contains(fragment.Id) || named.Contains(fragment.Id)) continue;
            var open = moneyByFragment[fragment.Id].FirstOrDefault(token => !settled.Contains(token.Value!.Value));
            if (open is not null)
                Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Unknown", [fragment.Id], [open.Id], "UncoveredPrintedAmount", true);
        }

        // Merchant name and address are printed text cited by fragment, never rewritten.
        string? Printed(string kind, int limit) => facts.GetValueOrDefault(kind).Refs is { } cited &&
            evidence.Fragments[cited[0]].Text is { } text && text.Length <= limit ? text : null;
        var merchantName = Printed("Merchant", 200);
        var address = Printed("Address", 200);
        string[] merchantEvidence = [.. merchantName is null ? [] : facts["Merchant"].Refs, .. address is null ? [] : facts["Address"].Refs];
        Token? Fact(string kind) => facts.GetValueOrDefault(kind).Token;
        var date = Fact("Date") is { } printedDate && DateOnly.TryParseExact(printedDate.Printed.Replace('.', '/').Replace('-', '/'),
            ["d/M/yyyy", "d/M/yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) ? parsedDate : (DateOnly?)null;
        var time = Fact("Time") is { } printedTime && TimeOnly.TryParseExact(printedTime.Printed, TimeFormats,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime)
            ? parsedTime.ToString(printedTime.Printed.Length > 5 ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture) : null;
        var document = new AiReceiptWireDocument(date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time, null,
            Fact("Number")?.Printed, Fact("Currency") is null ? null : "EUR", Fact("Total") is { Value: { } total } ? Format(total) : null, null,
            new AiReceiptWireDocumentEvidence(date is null ? null : Fact("Date")!.FragmentId, Fact("Total")?.FragmentId,
                Fact("Number")?.FragmentId, time is null ? null : Fact("Time")!.FragmentId, Fact("Currency")?.FragmentId));
        return new AiReceiptWireExtraction(
            new AiReceiptWireMerchant(merchantName, null, null, address, null, merchantEvidence.Distinct(StringComparer.Ordinal).ToArray()),
            document, new AiReceiptCoverage([geometry.PageIndex], incomplete),
            evidence.Fragments.Values.Select(fragment => new AiReceiptWireFragment(fragment.Id, geometry.PageIndex, geometry.Id,
                fragment.Order, fragment.Text, fragment.Bbox)).ToArray(),
            lines, adjustments, payments, warnings.ToArray(), anomalies.ToArray());

        // Records printed content that was not accepted. The raw printed text is that of the cited IDs that exist, or, when none
        // exists, of the fragments the named tokens are printed in. The amount is the named money token printed in that text,
        // else (when asked) the last printed amount of it.
        void Anomaly(string code, string kind, IReadOnlyList<string> cited, IEnumerable<string?> tokenIds, string reason, bool amountFallback)
        {
            var tokens = tokenIds.Select(id => id is null ? null : evidence.Tokens.GetValueOrDefault(Canonical(id))).OfType<Token>().ToArray();
            var ids = cited.Select(Canonical).Where(evidence.Fragments.ContainsKey).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) ids = tokens.Select(token => token.FragmentId).Distinct(StringComparer.Ordinal).ToArray();
            ids = ids.OrderBy(id => evidence.Fragments[id].Order).ToArray();
            var amount = tokens.FirstOrDefault(token => token.Form == "money" && ids.Contains(token.FragmentId)) ??
                (amountFallback ? evidence.Tokens.Values.LastOrDefault(token => token.Form == "money" && ids.Contains(token.FragmentId)) : null);
            anomalies.Add(new ReceiptAnomaly(code, kind, ids.Length == 0 ? null : string.Join('\n', ids.Select(id => evidence.Fragments[id].Text)),
                amount?.Printed, geometry.PageIndex, geometry.SegmentIndex, ids, reason));
            incomplete = true;
        }

        // Quantity, unit price and VAT rate are optional: a rejected token drops only that field of an accepted line.
        Token? Optional(AiReceiptEventRef item, string[] refs, string field, string? id, string[] forms)
        {
            var token = Resolve(id, refs, forms);
            if (id is not null && token is null)
                Anomaly(ReceiptAnomalyCodes.DroppedField, $"{item.Kind}.{field}", refs, [id], failure, false);
            return token;
        }

        string[]? Refs(IReadOnlyList<string> cited)
        {
            var ids = cited.Select(Canonical).ToArray();
            return ids.Length > 0 && ids.All(evidence.Fragments.ContainsKey) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length
                ? ids.OrderBy(id => evidence.Fragments[id].Order).ToArray() : null;
        }

        // An event is often cited by its description only, while its amount is printed on the next row or, when the layout reads
        // the price column separately, in another fragment on the same visual row. A known printed token names its own fragment;
        // that fragment joins the evidence (print order) only when it is adjacent in print order or on the same visual row as a
        // cited fragment (vertical overlap of at least half the smaller height), and no other fact or event of the answer cites
        // it, so an event can never take another row's amount. Header facts are never widened. Form and single-use checks
        // still apply afterwards.
        string[]? Widen(string[]? refs, params string?[] tokenIds)
        {
            if (refs is null) return null;
            var first = refs.Min(id => evidence.Fragments[id].Order);
            var last = refs.Max(id => evidence.Fragments[id].Order);
            var extra = tokenIds.Select(id => id is null ? null : evidence.Tokens.GetValueOrDefault(Canonical(id))?.FragmentId)
                .OfType<string>().Where(id => evidence.Fragments.ContainsKey(id) && !refs.Contains(id) && !citedByAnswer.Contains(id) &&
                    (evidence.Fragments[id].Order == first - 1 || evidence.Fragments[id].Order == last + 1 ||
                     refs.Any(cited => SameVisualRow(evidence.Fragments[cited].Bbox, evidence.Fragments[id].Bbox))))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (extra.Length == 0) return refs;
            warnings.Add("WidenedReference");
            return refs.Concat(extra).OrderBy(id => evidence.Fragments[id].Order).ToArray();
        }

        // The model sometimes cites the right rows of a line or discount but names the amount token of a later row (observed
        // live on long receipts). When the named token is printed outside the cited fragments and those fragments print exactly
        // one unused money token, that printed token is the amount: deterministic, never invented, flagged as a warning.
        // Payments, tender and change are excluded; any other case falls through to Resolve and its anomaly.
        Token? CitedAmount(AiReceiptEventRef item, string[] refs)
        {
            if (item.Kind is not ("Item" or "Service" or "Deposit" or "Return" or "Discount" or "Rounding") ||
                item.Amount is not { } id || !evidence.Tokens.TryGetValue(Canonical(id), out var named) || refs.Contains(named.FragmentId))
                return null;
            var own = evidence.Tokens.Values
                .Where(token => token.Form == "money" && refs.Contains(token.FragmentId) && !used.Contains(token.Id)).ToArray();
            if (own.Length != 1 || !used.Add(own[0].Id)) return null;
            warnings.Add("AmountFromCitedFragment");
            return own[0];
        }

        static bool SameVisualRow(AiBoundingBox? a, AiBoundingBox? b)
        {
            if (a is null || b is null || a.Height <= 0 || b.Height <= 0) return false;
            var overlap = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            return overlap >= Math.Min(a.Height, b.Height) / 2;
        }

        // A token must be listed, printed inside one of the cited fragments, of an allowed form and not already used.
        Token? Resolve(string? id, string[]? refs, string[] forms)
        {
            if (id is null || refs is null)
            {
                failure = id is null ? "MissingToken" : "InvalidFragmentReference";
                return null;
            }
            if (!evidence.Tokens.TryGetValue(Canonical(id), out var token)) return Reject("UnknownToken");
            if (!refs.Contains(token.FragmentId)) return Reject("TokenOutsideCitedFragments");
            if (!forms.Contains(token.Form)) return Reject("TokenFormNotAllowed");
            if ((token.Form == "date" && !DateOnly.TryParseExact(token.Printed, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) ||
                (token.Form == "time" && !TimeOnly.TryParseExact(token.Printed, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
                return Reject("InvalidPrintedValue");
            return used.Add(token.Id) ? token : Reject("TokenAlreadyUsed");
        }

        Token? Reject(string reason)
        {
            failure = reason;
            warnings.Add("DroppedReference");
            return null;
        }
    }

    // IDs are issued unpadded; a model writing L011 for L11 still names one listed ID, nothing else is accepted.
    private static string Canonical(string id)
        => IdShape.Match(id) is { Success: true } match ? match.Groups[1].Value + match.Groups[2].Value : id;

    private static readonly Regex IdShape = new("^([LN])0*([1-9][0-9]{0,4})$", RegexOptions.CultureInvariant);

    private static (string Form, decimal Value)? ReadNumber(string printed)
    {
        var amount = printed.TrimEnd('%').TrimEnd().Replace('−', '-');
        if (amount.EndsWith('-')) amount = "-" + amount[..^1];
        if (amount.Contains(',')) amount = amount.Replace(".", "").Replace(',', '.');
        if (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return null;
        var places = amount.Contains('.') ? amount.Length - amount.LastIndexOf('.') - 1 : 0;
        return (printed.EndsWith('%') ? "rate" : places switch { 2 => "money", 0 => "integer", _ => "decimal" }, value);
    }

    private static string? Format(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);
}
