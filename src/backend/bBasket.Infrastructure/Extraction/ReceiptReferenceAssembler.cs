using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>Role and Cells come from the transcriber's table reading; BoxQuality is an AiBoxQuality name.</summary>
    internal sealed record Fragment(string Id, int Order, string Text, AiBoundingBox? Bbox,
        string BoxQuality = nameof(AiBoxQuality.Detected), AiLayoutRole Role = AiLayoutRole.Text, IReadOnlyList<string>? Cells = null);
    internal sealed record Token(string Id, string FragmentId, string Printed, string Form, decimal? Value);
    internal sealed record Evidence(IReadOnlyDictionary<string, Fragment> Fragments, IReadOnlyDictionary<string, Token> Tokens,
        bool LayoutIncomplete);

    private const string CellSeparator = " | ";

    public static Evidence? Prepare(AiReceiptLayout layout)
    {
        var fragments = new Dictionary<string, Fragment>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, Token>(StringComparer.Ordinal);
        foreach (var line in layout.Lines)
        {
            var fragment = new Fragment($"L{fragments.Count + 1}", fragments.Count + 1, line.Text, line.Bbox, line.Quality.ToString(),
                line.Role, line.Cells);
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

    /// <summary>
    /// Table rows are shown cell by cell, separated by " | ", an empty cell kept empty, and marked by a role ("header" for the
    /// column header row, "row" for a data row), so the interpreter sees the table as printed instead of one run of text.
    /// Plain text fragments are unchanged. The stored printed text of a fragment is always its Text, never this presentation.
    /// </summary>
    public static string Prompt(Evidence evidence) => JsonSerializer.Serialize(evidence.Fragments.Values.Select(fragment => new PromptFragment(
        fragment.Id, fragment.Role switch { AiLayoutRole.TableHeader => "header", AiLayoutRole.TableRow => "row", _ => null },
        fragment.Role != AiLayoutRole.Text && fragment.Cells is { Count: > 0 } cells ? string.Join(CellSeparator, cells) : fragment.Text,
        evidence.Tokens.Values.Where(token => token.FragmentId == fragment.Id)
            .Select(token => new PromptToken(token.Id, token.Printed, token.Form)).ToArray())));

    private sealed record PromptFragment(string id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? role,
        string text, PromptToken[] tokens);
    private sealed record PromptToken(string id, string printed, string form);

    private static readonly string[] PurchaseKinds = ["Item", "Service", "Deposit", "Return"];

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
            var tokenless = fact.Kind is "Merchant" or "LegalName" or "Address";
            var token = tokenless ? null : Resolve(fact.Token, refs, fact.Kind switch
            {
                "Date" => ["date"], "Time" => ["time"], "Number" => ["serial", "integer"], "Currency" => ["currency"],
                "VatNumber" => ["integer"], "Total" => ["money"], _ => []
            });
            if (token is { } vat && fact.Kind == "VatNumber" && vat.Printed.Length < 8) token = Reject("InvalidPrintedValue");
            var reason = refs is null ? "InvalidFragmentReference" : !tokenless && token is null ? failure : null;
            if (reason is null && !facts.TryAdd(fact.Kind, (refs!, token))) reason = "DuplicateFact";
            if (reason is null) covered.UnionWith(refs!);
            else
            {
                warnings.Add("DroppedReference");
                // A currency named on a row that prints no currency token (the total row of a receipt whose euro sign is in the
                // column header) loses nothing economic: a warning, not a printed value for the user to re-enter.
                if (fact.Kind == "Currency" && refs is not null) continue;
                // A total named without any token must not borrow another printed amount of its rows (a VAT line) as "the amount".
                Anomaly(ReceiptAnomalyCodes.DroppedField, fact.Kind, fact.Refs, [fact.Token], reason, fact.Kind == "Total" && fact.Token is not null);
            }
        }

        var lines = new List<AiReceiptWireLine>();
        var adjustments = new List<AiReceiptWireAdjustment>();
        var applied = new List<(string[] Refs, string Method, decimal Amount)>();
        (string[] Refs, decimal Amount)? tendered = null, change = null;
        // Accepted events with the tokens they used: the token-level coverage check below runs once every event is known.
        var accepted = new List<(string Kind, string[] Refs, Token? Amount, Token? Quantity, Token? UnitPrice)>();
        var notes = new List<AiReceiptEventRef>();
        // Printed order of every fragment of an accepted fiscal event that is not a purchase row: an annotation never
        // jumps over one of them to reach an earlier article.
        var barriers = new List<int>();
        foreach (var fact in facts.Where(fact => fact.Key == "Total")) barriers.AddRange(fact.Value.Refs.Select(id => evidence.Fragments[id].Order));
        foreach (var item in answer.Events)
        {
            // Annotation rows are linked to their article once every purchase row is known.
            if (item.Kind == "Note") { notes.Add(item); continue; }
            var refs = item.Kind == "Info" ? Refs(item.Refs) : Widen(Refs(item.Refs), item.Amount, item.Quantity, item.UnitPrice, item.VatRate);
            // An informational amount line (subtotal, VAT breakdown, points) is acknowledged by reference only.
            if (item.Kind == "Info")
            {
                if (refs is not null) covered.UnionWith(refs);
                continue;
            }
            var purchase = PurchaseKinds.Contains(item.Kind);
            var amount = refs is null ? null : CitedAmount(item, refs) ?? Resolve(item.Amount, refs, ["money"]);
            // The optional fields below overwrite the shared failure reason: keep the one of the amount.
            var amountFailure = failure;
            // A purchase row without a usable amount is kept as a line without amount, unless it cites a fragment an accepted
            // line already cites (the same row named twice): that is a duplicate citation, not a second row.
            var repeated = purchase && amount is null && refs is not null && lines.Any(line => line.FragmentIds.Intersect(refs).Any());
            if (refs is null || repeated || (amount is null && !purchase && item.Kind != "Unknown"))
            {
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount],
                    refs is null ? "InvalidFragmentReference" : amountFailure, true);
                continue;
            }
            var ok = true;
            var text = string.Join('\n', refs.Select(id => evidence.Fragments[id].Text));
            switch (item.Kind)
            {
                case "Item" or "Service" or "Deposit" or "Return" or "Unknown":
                    if (item.Kind == "Unknown") incomplete = true;
                    var quantity = Optional(item, refs, "Quantity", item.Quantity, Quantities);
                    var unitPrice = Optional(item, refs, "UnitPrice", item.UnitPrice, Quantities);
                    var rate = Optional(item, refs, "VatRate", item.VatRate, ["rate"]);
                    // A purchase row whose amount is missing or unreadable is kept as a line without amount: never a silent loss.
                    if (amount is null && purchase)
                    {
                        warnings.Add("LineAmountMissing");
                        Anomaly(ReceiptAnomalyCodes.UnreadAmount, item.Kind, refs, [item.Amount], item.Amount is null ? "MissingToken" : amountFailure,
                            false, anyForm: true);
                    }
                    // Quantity and unit price are kept only when they reproduce the printed line amount.
                    var consistent = quantity?.Value is { } q && q > 0 && unitPrice?.Value is { } u && u >= 0 && amount?.Value is { } a &&
                        decimal.Round(q * u, 2, MidpointRounding.AwayFromZero) == decimal.Abs(a);
                    lines.Add(new AiReceiptWireLine(lines.Count + 1, text, item.Kind == "Item" ? "Product" : item.Kind,
                        consistent ? Format(quantity!.Value) : null, consistent ? "Printed" : "Unknown", null,
                        consistent ? Format(unitPrice!.Value) : null, consistent ? "Printed" : "Unknown",
                        amount is null ? null : Format(amount.Value), rate?.Value is >= 0 and <= 100 ? rate.Value : null,
                        null, geometry.PageIndex, refs));
                    accepted.Add((item.Kind, refs, amount, quantity, unitPrice));
                    break;
                case "Discount" when amount!.Value is not < 0m:
                    // A discount reduces the total: an amount that is not negative is a misread or a mislabelled row.
                    ok = false;
                    warnings.Add("DroppedReference");
                    Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount], "DiscountAmountNotNegative", true);
                    break;
                case "Discount" or "Rounding":
                    adjustments.Add(new AiReceiptWireAdjustment(refs, text, null, Format(amount!.Value), item.Kind, "Counted", "Unknown"));
                    accepted.Add((item.Kind, refs, amount, null, null));
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                case "AppliedPayment":
                    applied.Add((refs, item.Method ?? "Unknown", amount!.Value!.Value));
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                case "Tendered" when tendered is null:
                    tendered = (refs, amount!.Value!.Value);
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                case "Change" when change is null:
                    change = (refs, amount!.Value!.Value);
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                default:
                    ok = false;
                    warnings.Add("DroppedReference");
                    Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount],
                        item.Kind is "Tendered" or "Change" ? "DuplicateEvent" : "UnsupportedEventKind", true);
                    break;
            }
            if (ok) covered.UnionWith(refs);
        }

        // Every printed payment amount the answer named settles coverage, counted or not: it is printed and accounted for.
        var printedPayments = applied.Select(payment => payment.Amount)
            .Concat(new[] { tendered?.Amount, change?.Amount }.OfType<decimal>()).ToArray();
        string LabelOf(string[] refs) => string.Join(' ', refs.Select(id => evidence.Fragments[id].Text)).ToUpperInvariant();

        // A tender whose own printed label names a meal voucher or an electronic payment ("Ticket 10,00") is that payment
        // applied in full, not cash handed over: there is nothing to give change on.
        if (tendered is { } labelledTender && PaymentLabel.MethodOf(LabelOf(labelledTender.Refs)) is { } tenderMethod and not "Cash")
        {
            applied.Add((labelledTender.Refs, tenderMethod, labelledTender.Amount));
            tendered = null;
            warnings.Add("TenderReadAsPayment");
        }
        // Change is printed as change ("RESTO"). Without that label, or without any cash tender, the row is the amount paid
        // repeated by the receipt ("Importo pagato"): acknowledged, never counted. A labelled change without a tender is reported.
        if (change is { } given && (tendered is null || !PaymentLabel.IsChange(LabelOf(given.Refs))))
        {
            if (PaymentLabel.IsChange(LabelOf(given.Refs)))
                Anomaly(ReceiptAnomalyCodes.DroppedEvent, "Change", given.Refs, [], "ChangeWithoutTender", false);
            else warnings.Add("PaymentSummaryNotCounted");
            change = null;
        }
        // The method named by the payment's own printed label wins over the interpreter's guess when it is unambiguous.
        for (var index = 0; index < applied.Count; index++)
        {
            if (PaymentLabel.MethodOf(LabelOf(applied[index].Refs)) is not { } method || method == applied[index].Method) continue;
            applied[index] = applied[index] with { Method = method };
            warnings.Add("PaymentMethodFromLabel");
        }
        // Cash applied to the receipt is the printed tender less the printed change, never an applied payment of its own: when the
        // answer also names cash as an applied payment, that payment (often the amount handed over) is ignored.
        if (tendered is not null && applied.RemoveAll(payment => payment.Method == "Cash") > 0) warnings.Add("CashAppliedPaymentIgnored");
        // A payment-detail section ("DETTAGLIO FORME DI PAGAMENTO") repeats the payments of the fiscal block. A payment read only
        // from that section is not counted when the fiscal block holds a payment of the same method and amount (paired one to
        // one by provenance, never by amount alone); a detail payment with no counterpart is the only evidence and is counted.
        var detailStart = evidence.Fragments.Values.Where(fragment => PaymentLabel.IsDetailHeading(fragment.Text))
            .Select(fragment => (int?)fragment.Order).Min();
        if (detailStart is { } start)
        {
            bool InDetail((string[] Refs, string Method, decimal Amount) payment) => payment.Refs.All(id => evidence.Fragments[id].Order > start);
            var fiscal = applied.Where(payment => !InDetail(payment)).ToList();
            if (tendered is { } cashTender) fiscal.Add((cashTender.Refs, "Cash", cashTender.Amount - (change?.Amount ?? 0m)));
            var repeated = new List<(string[] Refs, string Method, decimal Amount)>();
            foreach (var payment in applied.Where(InDetail).ToList())
            {
                var match = fiscal.FindIndex(item => item.Method == payment.Method && item.Amount == payment.Amount);
                if (match < 0) continue;
                fiscal.RemoveAt(match);
                repeated.Add(payment);
            }
            if (repeated.Count > 0)
            {
                applied.RemoveAll(payment => repeated.Any(item => ReferenceEquals(item.Refs, payment.Refs)));
                warnings.Add("PaymentDetailNotCounted");
            }
        }
        var payments = applied.Select(payment => new AiReceiptWirePayment(payment.Refs, payment.Method, Format(payment.Amount), null, null,
            string.Join('\n', payment.Refs.Select(id => evidence.Fragments[id].Text)))).ToList();
        if (tendered is { } cash)
        {
            var cashRefs = cash.Refs.Concat(change?.Refs ?? []).Distinct(StringComparer.Ordinal).ToArray();
            payments.Add(new AiReceiptWirePayment(cashRefs, "Cash", Format(cash.Amount - (change?.Amount ?? 0m)), Format(cash.Amount),
                change is null ? null : Format(change.Value.Amount), string.Join('\n', cashRefs.Select(id => evidence.Fragments[id].Text))));
        }
        // The same amount applied twice in distinct fragments is usually the payment detail repeated in a footer. It is not
        // removed (two equal vouchers are legitimate): it is reported, and the ledger compares the applied total with the due.
        if (applied.GroupBy(payment => payment.Amount).Any(group => group.Count() > 1)) warnings.Add("RepeatedPaymentAmount");
        if (lines.Count == 0 && adjustments.Count == 0)
        {
            incomplete = true;
            warnings.Add("ManualReviewRequired");
        }

        // Token-level coverage: a money amount printed in a fragment an accepted event cites, that the event did not use (two
        // identical rows cited by one event, a second price on the row) is an uncovered amount. Exempt: a printed unit price that,
        // with the event's quantity, reproduces the line amount.
        var flagged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (kind, refs, amount, quantity, unitPrice) in accepted)
        {
            foreach (var open in evidence.Tokens.Values.Where(token => token.Form == "money" && token.Value is not null and not 0m &&
                         refs.Contains(token.FragmentId) && !used.Contains(token.Id)))
            {
                var isUnitPrice = quantity?.Value is { } count && count > 0 && amount?.Value is { } lineTotal &&
                    decimal.Round(count * open.Value!.Value, 2, MidpointRounding.AwayFromZero) == decimal.Abs(lineTotal);
                if (isUnitPrice || !flagged.Add(open.Id)) continue;
                Anomaly(ReceiptAnomalyCodes.UncoveredAmount, kind, [open.FragmentId], [open.Id], "UnusedAmountInCitedRows", false);
            }
        }

        // Annotation rows (promotion labels, offer text) belong to the article they follow. The answer names it; a missing or
        // implausible parent falls back to the closest accepted line before the annotation in print order, unless a payment,
        // adjustment or total sits in between. A row with an amount is not an annotation: that amount was misplaced by the
        // transcription or is a real economic row, and is reported, never attached.
        var annotations = new Dictionary<int, List<string>>();
        foreach (var note in notes)
        {
            var refs = Refs(note.Refs);
            if (refs is null)
            {
                warnings.Add("DroppedReference");
                continue;
            }
            var fresh = refs.Where(id => !covered.Contains(id)).ToArray();
            if (fresh.Length < refs.Length) warnings.Add("AnnotationOverlapsEvent");
            var attachable = new List<string>();
            foreach (var id in fresh)
            {
                if (evidence.Tokens.Values.FirstOrDefault(token => token.FragmentId == id && token.Form == "money" && token.Value is not null and not 0m)
                    is { } printed)
                {
                    Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Note", [id], [printed.Id], "AmountOnAnnotationRow", false);
                    covered.Add(id);
                }
                else attachable.Add(id);
            }
            if (attachable.Count == 0) continue;
            covered.UnionWith(attachable);
            var firstOrder = attachable.Min(id => evidence.Fragments[id].Order);
            int LastOrder(AiReceiptWireLine line) => line.FragmentIds.Max(id => evidence.Fragments[id].Order);
            var parent = note.Parent is { } named && evidence.Fragments.ContainsKey(Canonical(named)) ? Canonical(named) : null;
            var target = parent is null ? null : lines.LastOrDefault(line => line.FragmentIds.Contains(parent) && LastOrder(line) < firstOrder);
            if (target is null)
            {
                var previous = lines.Where(line => LastOrder(line) < firstOrder).OrderByDescending(LastOrder).FirstOrDefault();
                if (previous is not null && !barriers.Any(order => order > LastOrder(previous) && order < firstOrder)) target = previous;
            }
            if (target is null)
            {
                warnings.Add("AnnotationUnlinked");
                continue;
            }
            if (!annotations.TryGetValue(target.Sequence, out var attached)) annotations[target.Sequence] = attached = [];
            attached.AddRange(attachable);
        }
        if (annotations.Count > 0)
            lines = lines.Select(line => annotations.TryGetValue(line.Sequence, out var attached)
                ? line with { AnnotationFragmentIds = attached.Distinct(StringComparer.Ordinal)
                    .OrderBy(id => evidence.Fragments[id].Order).ToArray() } : line).ToList();

        // Coverage: a printed line carrying an amount that no accepted fact or event cites, and that no anomaly already
        // names, is an uncovered amount. A line only repeating an amount already settled (printed total, payment, tender,
        // change) adds no economic event; zero amounts are ignored. Informational lines are acknowledged as Info events.
        // A table row (or a row with a rate and a further number) that nothing cites and whose amount is not a readable money
        // value is a purchase row the interpreter skipped: reported, never silent.
        var settled = new HashSet<decimal>(printedPayments);
        if (facts.GetValueOrDefault("Total").Token?.Value is { } printedTotal) settled.Add(printedTotal);
        // No purchase row is printed after the fiscal total: rows below it (payment terminal slip, terminal and card codes) are
        // not skipped articles. A printed amount there that nothing accounts for is still reported as uncovered.
        var totalOrder = facts.TryGetValue("Total", out var totalFact) ? totalFact.Refs.Max(id => evidence.Fragments[id].Order) : (int?)null;
        var namedByAnomaly = anomalies.SelectMany(anomaly => anomaly.FragmentIds).ToHashSet(StringComparer.Ordinal);
        var moneyByFragment = evidence.Tokens.Values.Where(token => token.Form == "money" && token.Value is not null and not 0m)
            .ToLookup(token => token.FragmentId, StringComparer.Ordinal);
        foreach (var fragment in evidence.Fragments.Values)
        {
            if (covered.Contains(fragment.Id) || namedByAnomaly.Contains(fragment.Id)) continue;
            var open = moneyByFragment[fragment.Id].FirstOrDefault(token => !settled.Contains(token.Value!.Value));
            if (open is not null)
                Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Unknown", [fragment.Id], [open.Id], "UncoveredPrintedAmount", true);
            else if (!moneyByFragment[fragment.Id].Any() && !(fragment.Order > totalOrder) && LooksLikePurchaseRow(fragment, out var numericId))
                Anomaly(ReceiptAnomalyCodes.UncitedRow, "Unknown", [fragment.Id], [numericId], "UnreadAmountInPrintedRow", false, anyForm: true);
        }

        // Header text is printed text cited by fragment, never rewritten. Several fragments (an address on two rows) are joined
        // in print order by one space; the VAT number is the printed digits of the cited token, leading zeros kept.
        string? Printed(string kind, int limit) => facts.GetValueOrDefault(kind).Refs is { Length: > 0 } cited &&
            string.Join(' ', cited.Select(id => evidence.Fragments[id].Text)) is { } text && text.Length <= limit ? text : null;
        var merchantName = Printed("Merchant", 200);
        var legalName = Printed("LegalName", 200);
        var address = Printed("Address", 200);
        var vatNumber = facts.GetValueOrDefault("VatNumber").Token?.Printed;
        string[] merchantEvidence =
        [
            .. merchantName is null ? [] : facts["Merchant"].Refs, .. legalName is null ? [] : facts["LegalName"].Refs,
            .. address is null ? [] : facts["Address"].Refs, .. vatNumber is null ? [] : facts["VatNumber"].Refs
        ];
        Token? Fact(string kind) => facts.GetValueOrDefault(kind).Token;
        var date = Fact("Date") is { } printedDate && DateOnly.TryParseExact(printedDate.Printed.Replace('.', '/').Replace('-', '/'),
            ["d/M/yyyy", "d/M/yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) ? parsedDate : (DateOnly?)null;
        var time = Fact("Time") is { } printedTime && TimeOnly.TryParseExact(printedTime.Printed, TimeFormats,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime)
            ? parsedTime.ToString(printedTime.Printed.Length > 5 ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture) : null;
        var declaredTotal = Fact("Total") is { Value: { } total } ? Format(total) : null;
        // An absent merchant, date or total stays absent: it is signalled, never reconstructed (a total rebuilt from the lines
        // or the payments would make the ledger agree with itself).
        if (merchantName is null && legalName is null) warnings.Add("MissingFact:Merchant");
        if (date is null) warnings.Add("MissingFact:Date");
        if (declaredTotal is null) warnings.Add("MissingFact:Total");
        var document = new AiReceiptWireDocument(date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time, null,
            Fact("Number")?.Printed, Fact("Currency") is null ? null : "EUR", declaredTotal, null,
            new AiReceiptWireDocumentEvidence(date is null ? null : Fact("Date")!.FragmentId, Fact("Total")?.FragmentId,
                Fact("Number")?.FragmentId, time is null ? null : Fact("Time")!.FragmentId, Fact("Currency")?.FragmentId));
        return new AiReceiptWireExtraction(
            new AiReceiptWireMerchant(merchantName, legalName, vatNumber, address, null, merchantEvidence.Distinct(StringComparer.Ordinal).ToArray()),
            document, new AiReceiptCoverage([geometry.PageIndex], incomplete),
            evidence.Fragments.Values.Select(fragment => new AiReceiptWireFragment(fragment.Id, geometry.PageIndex, geometry.Id,
                fragment.Order, fragment.Text, fragment.Bbox, fragment.BoxQuality)).ToArray(),
            lines, adjustments, payments, warnings.ToArray(), anomalies.ToArray());

        // Records printed content that was not accepted. The raw printed text is that of the cited IDs that exist, or, when none
        // exists, of the fragments the named tokens are printed in. The amount is the named money token printed in that text,
        // else (when asked) the last printed amount of it. anyForm: the named token is shown whatever its form (an unreadable
        // price such as "0,0" is not a money token but is what the owner needs to see).
        void Anomaly(string code, string kind, IReadOnlyList<string> cited, IEnumerable<string?> tokenIds, string reason, bool amountFallback,
            bool anyForm = false)
        {
            var tokens = tokenIds.Select(id => id is null ? null : evidence.Tokens.GetValueOrDefault(Canonical(id))).OfType<Token>().ToArray();
            var ids = cited.Select(Canonical).Where(evidence.Fragments.ContainsKey).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) ids = tokens.Select(token => token.FragmentId).Distinct(StringComparer.Ordinal).ToArray();
            ids = ids.OrderBy(id => evidence.Fragments[id].Order).ToArray();
            var amount = tokens.FirstOrDefault(token => (anyForm || token.Form == "money") && ids.Contains(token.FragmentId)) ??
                (amountFallback ? evidence.Tokens.Values.LastOrDefault(token => token.Form == "money" && ids.Contains(token.FragmentId)) : null);
            anomalies.Add(new ReceiptAnomaly(code, kind, ids.Length == 0 ? null : string.Join('\n', ids.Select(id => evidence.Fragments[id].Text)),
                amount?.Printed, geometry.PageIndex, geometry.SegmentIndex, ids, reason));
            incomplete = true;
        }

        // A fragment is a skipped purchase row when it is a table data row with a digit beyond its first (description) cell, or,
        // without table cells (a list region), prints a VAT rate. Column headers and plain text never are. amountToken is the last
        // non-rate numeric token of the row (the unreadable price as printed), when there is one.
        bool LooksLikePurchaseRow(Fragment fragment, out string? amountToken)
        {
            var numeric = evidence.Tokens.Values.Where(token => token.FragmentId == fragment.Id && token.Form is "money" or "decimal" or "integer" or "rate")
                .ToArray();
            amountToken = numeric.LastOrDefault(token => token.Form != "rate")?.Id;
            if (fragment.Role == AiLayoutRole.TableHeader) return false;
            if (fragment.Role == AiLayoutRole.TableRow && fragment.Cells is { Count: > 1 } cells)
                return cells.Skip(1).Any(cell => cell.Any(char.IsAsciiDigit));
            return numeric.Any(token => token.Form == "rate");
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

/// <summary>
/// What the printed label of a payment row says about it (Italian receipts): the payment method it names, whether it is a
/// change row and whether it opens the payment-detail section. Only printed words count; amounts never decide.
/// </summary>
internal static class PaymentLabel
{
    private static readonly (string Method, Regex Words)[] Methods =
    [
        ("Voucher", new(@"\b(TICKET|BUON[OI]|PASTO|EDENRED|ENDERED|VOUCHER)\b", RegexOptions.CultureInvariant)),
        ("Card", new(@"\b(CARTA|CARTE|BANCOMAT|PAGOBANCOMAT|ELETTRONIC[OA]|SATISPAY|POS|CREDITO|DEBITO|MASTERCARD|VISA|MAESTRO|AMEX)\b", RegexOptions.CultureInvariant)),
        ("Cash", new(@"\b(CONTANT[EI]|CASH|DENARO)\b", RegexOptions.CultureInvariant)),
    ];

    private static readonly Regex Change = new(@"\b(RESTO|CHANGE)\b", RegexOptions.CultureInvariant);
    private static readonly Regex DetailHeading = new(@"\bDETTAGLIO\s+(FORME\s+DI\s+)?PAGAMENT", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The single method the label names, or null when it names none or more than one.</summary>
    public static string? MethodOf(string upperLabel)
    {
        var named = Methods.Where(entry => entry.Words.IsMatch(upperLabel)).Select(entry => entry.Method).ToArray();
        return named.Length == 1 ? named[0] : null;
    }

    public static bool IsChange(string upperLabel) => Change.IsMatch(upperLabel);

    public static bool IsDetailHeading(string text) => DetailHeading.IsMatch(text);
}
