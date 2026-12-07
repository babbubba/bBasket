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
    private static readonly string[] DateFormats =
        ["d/M/yyyy", "d/M/yy", "d-M-yyyy", "d-M-yy", "d.M.yyyy", "d.M.yy"];
    private static readonly string[] TimeFormats = ["H:mm", "H:mm:ss"];
    private static readonly string[] Quantities = ["integer", "decimal", "money"];

    private const string CellSeparator = " | ";
    /// <summary>Informational amounts searched exhaustively for subsets explaining the reconciliation (2^12 subsets at most).</summary>
    private const int MaxInformationalSubset = 12;

    // The canonical evidence (records, tokenizer and builder) lives in ReceiptEvidence.cs (ADR-36): Prepare delegates to it.
    // provenance is the segment-level provenance (transcriber contract, provider): kept on the evidence and its lines, unused by
    // Prompt and Assemble until the canonical-evidence work packages consume it.
    public static ReceiptEvidence? Prepare(AiReceiptLayout layout, AiEvidenceProvenance? provenance = null)
        => ReceiptEvidence.Build(layout, provenance);

    /// <summary>
    /// Table rows are shown cell by cell, separated by " | ", an empty cell kept empty, and marked by a role ("header" for the
    /// column header row, "row" for a data row), so the interpreter sees the table as printed instead of one run of text.
    /// Plain text fragments are unchanged. The stored printed text of a fragment is always its Text, never this presentation.
    /// </summary>
    public static string Prompt(ReceiptEvidence evidence) => JsonSerializer.Serialize(evidence.Fragments.Values.Select(fragment => new PromptFragment(
        fragment.Id, fragment.Role switch { AiLayoutRole.TableHeader => "header", AiLayoutRole.TableRow => "row", _ => null },
        fragment.Role != AiLayoutRole.Text && fragment.Cells is { Count: > 0 } cells ? string.Join(CellSeparator, cells) : fragment.Text,
        evidence.Tokens.Values.Where(token => token.FragmentId == fragment.Id)
            .Select(token => new PromptToken(token.Id, token.Printed, token.Form)).ToArray())));

    private sealed record PromptFragment(string id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? role,
        string text, PromptToken[] tokens);
    private sealed record PromptToken(string id, string printed, string form);

    /// <summary>
    /// The interpreter input for a contract version: receipt-interpret-v6 adds compact spatial references (see
    /// <see cref="PromptV6"/>); every other version gets the v5 presentation, byte for byte.
    /// </summary>
    public static string Prompt(ReceiptEvidence evidence, string contractVersion)
        => contractVersion == AiContracts.ReceiptV6.Version ? PromptV6(evidence) : Prompt(evidence);

    /// <summary>
    /// receipt-interpret-v6: the v5 presentation plus, per fragment, "row" = the ID of its visual row (fragments printed side by
    /// side on one printed line share it; omitted when the position is unknown or the row is ambiguous within the box tolerance
    /// of <see cref="ReceiptSpatialRules"/>) and, per token, "cell" = the index of the table cell it is printed in (omitted when
    /// unknown). No coordinates: the model is told which fragments share a row, never asked to do geometry, and the
    /// deterministic spatial check of <see cref="Assemble"/> stays the only guarantee. IDs and tokens are those of v5.
    /// </summary>
    public static string PromptV6(ReceiptEvidence evidence)
    {
        var rows = ReceiptSpatialRules.VisualRows(evidence.Fragments.Values);
        return JsonSerializer.Serialize(evidence.Fragments.Values.Select(fragment => new PromptFragmentV6(
            fragment.Id, fragment.Role switch { AiLayoutRole.TableHeader => "header", AiLayoutRole.TableRow => "row", _ => null },
            rows[fragment.Id],
            fragment.Role != AiLayoutRole.Text && fragment.Cells is { Count: > 0 } cells ? string.Join(CellSeparator, cells) : fragment.Text,
            evidence.Tokens.Values.Where(token => token.FragmentId == fragment.Id)
                .Select(token => new PromptTokenV6(token.Id, token.Printed, token.Form, token.CellIndex)).ToArray())));
    }

    private sealed record PromptFragmentV6(string id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? role,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? row, string text, PromptTokenV6[] tokens);
    private sealed record PromptTokenV6(string id, string printed, string form,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? cell);

    private static readonly string[] PurchaseKinds = ["Item", "Service", "Deposit", "Return"];
    // Kinds whose missing amount may be recovered from the single unused amount of their verified visual row.
    private static readonly string[] RecoverableKinds = ["Item", "Service", "Deposit", "Return", "AppliedPayment", "Tendered", "Change"];

    /// <summary>
    /// An accepted economic association to check against the geometry: a line (Line = index in the line list), an adjustment,
    /// a payment (Payment) or the printed total (Kind "Total"). Amount, Quantity, UnitPrice and Rate are the printed tokens used.
    /// </summary>
    private sealed class Claim(string kind, string[] refs, EvidenceToken? amount)
    {
        public string Kind { get; } = kind;
        public string[] Refs { get; } = refs;
        public EvidenceToken? Amount { get; set; } = amount;
        public EvidenceToken? Quantity { get; init; }
        public EvidenceToken? UnitPrice { get; init; }
        public EvidenceToken? Rate { get; init; }
        public int? Line { get; init; }
        public AiReceiptWireAdjustment? Adjustment { get; init; }
        public bool Payment { get; init; }
        /// <summary>An optional field of the event was dropped by the spatial check: the line is never Verified.</summary>
        public bool OptionalConflict { get; set; }
        /// <summary>A row this event cites is cited by another purchase or adjustment event too: never Verified.</summary>
        public bool Shared { get; set; }
        /// <summary>The amount comes from a row added by widening (print order only) that has its own text and supplies only the amount: never Verified.</summary>
        public bool WidenedAmount { get; init; }
        public ReceiptSpatialRules.Outcome Outcome { get; set; } = new(AiAmountAssociation.Unverified);
        public bool Economic => !Payment && Kind != "Total";
    }

    public static AiReceiptWireExtraction Assemble(ReceiptEvidence evidence, AiReceiptReferences answer, ReceiptSegmentGeometry geometry)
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
        var facts = new Dictionary<string, (string[] Refs, EvidenceToken? Token)>(StringComparer.Ordinal);
        var tokensByFragment = evidence.Tokens.Values.ToLookup(token => token.FragmentId, StringComparer.Ordinal);
        // Plan requirement 6 (round 3, moved before every rule in round 4, m1): a total or payment cited by its amount box alone,
        // printed beside its label in a separate box, takes that label into its cited rows before anything reads them (payment
        // method, change, tender read as a voucher, wire evidence). See AdoptableLabel: structure and print order only; any doubt
        // keeps the amount Unverified with the row reported, never dropped.
        var adoptedLabels = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        AdoptLabels();
        // A total that cites only its label (no printed amount in its rows) is recovered, if at all, once every event is known:
        // it must never take an amount an event names.
        (AiReceiptFactRef Fact, string[] Refs, string Reason)? pendingTotal = null;
        foreach (var fact in answer.Facts)
        {
            var refs = WithLabel(fact, Refs(fact.Refs));
            // A total naming the amount of a payment row (see PaymentRowToken) leaves that token to the payment: one printed amount is
            // never two economic claims, and a total read from its own payment would only confirm itself. The total takes the amount
            // printed on its own labelled row among its cited rows (see TotalRowToken), or is recovered like a total cited by its
            // label only (its other cited rows printing no amount); otherwise it is reported.
            if (fact.Kind == "Total" && refs is not null && PaymentRowToken(fact.Token) is { } paymentToken)
            {
                var rest = refs.Where(id => id != paymentToken.FragmentId).ToArray();
                if (!facts.ContainsKey(fact.Kind) && TotalRowToken(rest, paymentToken) is { } own && used.Add(own.Id))
                {
                    facts[fact.Kind] = ([own.FragmentId], own);
                    covered.Add(own.FragmentId);
                    warnings.Add("AmountFromCitedFragment");
                    continue;
                }
                if (rest.Length > 0 && pendingTotal is null && !PrintsMoney(rest))
                {
                    pendingTotal = (fact, rest, "TokenAlreadyUsed");
                    continue;
                }
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedField, fact.Kind, Cited(fact, fact.Refs), [fact.Token], "TokenAlreadyUsed", true);
                continue;
            }
            // The printed total, like an event, may name its amount in the fragment beside its label (ADR-36, D3).
            if (fact.Kind == "Total") refs = Widen(refs, fact.Token);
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
                if (fact.Kind == "Total" && refs is not null && pendingTotal is null && !PrintsMoney(refs))
                {
                    pendingTotal = (fact, refs, reason);
                    continue;
                }
                warnings.Add("DroppedReference");
                // A currency named on a row that prints no currency token (the total row of a receipt whose euro sign is in the
                // column header) loses nothing economic: a warning, not a printed value for the user to re-enter.
                if (fact.Kind == "Currency" && refs is not null) continue;
                // A total named without any token must not borrow another printed amount of its rows (a VAT line) as "the amount".
                Anomaly(ReceiptAnomalyCodes.DroppedField, fact.Kind, Cited(fact, fact.Refs), [fact.Token], reason, fact.Kind == "Total" && fact.Token is not null);
            }
        }

        var lines = new List<AiReceiptWireLine>();
        var adjustments = new List<AiReceiptWireAdjustment>();
        var applied = new List<(string[] Refs, string Method, decimal Amount)>();
        (string[] Refs, decimal Amount)? tendered = null, change = null;
        // Accepted events with the tokens they used: the spatial check and the token-level coverage check below run once every
        // event is known.
        var claims = new List<Claim>();
        var notes = new List<AiReceiptEventRef>();
        // Rows acknowledged as informational (subtotal, VAT breakdown, points): checked once the total and payments are known.
        var infos = new List<string[]>();
        string LabelOf(IEnumerable<string> refs) => string.Join(' ', refs.Select(id => evidence.Fragments[id].Text)).ToUpperInvariant();
        // Printed order of every fragment of an accepted fiscal event that is not a purchase row: an annotation never
        // jumps over one of them to reach an earlier article.
        var barriers = new List<int>();
        foreach (var item in answer.Events)
        {
            // Annotation rows are linked to their article once every purchase row is known.
            if (item.Kind == "Note") { notes.Add(item); continue; }
            var original = WithLabel(item, Refs(item.Refs));
            var refs = item.Kind == "Info" ? original : Widen(original, item.Amount, item.Quantity, item.UnitPrice, item.VatRate);
            // Rows the widening added by print order only (not on the visual row of a cited row): see WidenedAmount (MJ2).
            var widenedApart = refs is null || original is null ? []
                : refs.Except(original, StringComparer.Ordinal).Where(id => !original.Any(cited =>
                    ReceiptSpatialRules.NominalSameRow(evidence.Fragments[cited], evidence.Fragments[id]))).ToHashSet(StringComparer.Ordinal);
            // An informational amount line (subtotal, VAT breakdown, points) is acknowledged by reference only.
            if (item.Kind == "Info")
            {
                if (refs is not null)
                {
                    covered.UnionWith(refs);
                    infos.Add(refs);
                }
                continue;
            }
            var purchase = PurchaseKinds.Contains(item.Kind);
            var amount = refs is null ? null : CitedAmount(item, refs) ?? Resolve(item.Amount, refs, ["money"]);
            // The optional fields below overwrite the shared failure reason: keep the one of the amount.
            var amountFailure = failure;
            // An event citing only its description or label (no printed amount in its rows) takes the single unused amount of its
            // verified visual row (amount column read as a separate box), flagged; never from an uncertain position (ADR-36, D3).
            if (refs is not null && amount is null && RecoverableKinds.Contains(item.Kind) && RowAmount(refs, total: false, item.Amount) is { } found)
            {
                (refs, amount) = (found.Refs, found.Token);
                warnings.Add(found.Warning);
            }
            // A purchase row without a usable amount is kept as a line without amount, unless it cites a fragment an accepted
            // line already cites (the same row named twice): that is a duplicate citation, not a second row.
            var repeated = purchase && amount is null && refs is not null && lines.Any(line => line.FragmentIds.Intersect(refs).Any());
            if (refs is null || repeated || (amount is null && !purchase && item.Kind != "Unknown"))
            {
                // The accepted line citing the same row cannot be Verified either (B1 c): which event the row belongs to is unknown,
                // e.g. an article that took the amount printed on the next article's row, whose own event is the one dropped here.
                if (repeated)
                    foreach (var claim in claims.Where(claim => claim.Line is not null && claim.Refs.Intersect(refs!).Any()))
                        claim.Shared = true;
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, Cited(item, item.Refs), [item.Amount],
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
                    // spatial-v1 for the optional fields: a quantity, unit price or VAT rate printed on a row of another fact or
                    // event is dropped (SpatialConflict) and that row leaves this event (its text is not this line's).
                    var optionalConflict = false;
                    (quantity, refs, optionalConflict) = ForeignOptional(item, refs, amount, "Quantity", quantity, optionalConflict);
                    (unitPrice, refs, optionalConflict) = ForeignOptional(item, refs, amount, "UnitPrice", unitPrice, optionalConflict);
                    (rate, refs, optionalConflict) = ForeignOptional(item, refs, amount, "VatRate", rate, optionalConflict);
                    text = string.Join('\n', refs.Select(id => evidence.Fragments[id].Text));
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
                    // MJ2: an amount taken from a row the widening added by print order, a row with a text of its own that supplies
                    // only the amount (not the quantity and unit price of a detail row), may be the next article's: never Verified.
                    var widenedAmount = amount is not null && widenedApart.Contains(amount.FragmentId) &&
                        HasOwnText(evidence.Fragments[amount.FragmentId]) &&
                        !(consistent && quantity!.FragmentId == amount.FragmentId && unitPrice!.FragmentId == amount.FragmentId);
                    claims.Add(new Claim(item.Kind, refs, amount)
                    {
                        Quantity = quantity, UnitPrice = unitPrice, Rate = rate, Line = lines.Count - 1, OptionalConflict = optionalConflict,
                        WidenedAmount = widenedAmount
                    });
                    break;
                case "Discount" when amount!.Value is not < 0m:
                    // A discount reduces the total: an amount that is not negative is a misread or a mislabelled row.
                    ok = false;
                    warnings.Add("DroppedReference");
                    Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, item.Refs, [item.Amount], "DiscountAmountNotNegative", true);
                    break;
                case "Discount" or "Rounding":
                    var adjustment = new AiReceiptWireAdjustment(refs, text, null, Format(amount!.Value), item.Kind, "Counted", "Unknown");
                    adjustments.Add(adjustment);
                    claims.Add(new Claim(item.Kind, refs, amount) { Adjustment = adjustment });
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                case "AppliedPayment":
                    applied.Add((refs, item.Method ?? "Unknown", amount!.Value!.Value));
                    claims.Add(new Claim(item.Kind, refs, amount) { Payment = true });
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                // A tender whose own printed label names a meal voucher or an electronic payment ("Ticket 10,00") is that payment
                // applied in full, not cash handed over, whatever the order of the tenders: never a second cash tender (EVR1).
                case "Tendered" when PaymentLabel.MethodOf(LabelOf(refs)) is { } labelled and not "Cash":
                    applied.Add((refs, labelled, amount!.Value!.Value));
                    claims.Add(new Claim(item.Kind, refs, amount) { Payment = true });
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    warnings.Add("TenderReadAsPayment");
                    break;
                case "Tendered" when tendered is null:
                    tendered = (refs, amount!.Value!.Value);
                    claims.Add(new Claim(item.Kind, refs, amount) { Payment = true });
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                case "Change" when change is null:
                    change = (refs, amount!.Value!.Value);
                    claims.Add(new Claim(item.Kind, refs, amount) { Payment = true });
                    barriers.AddRange(refs.Select(id => evidence.Fragments[id].Order));
                    break;
                default:
                    ok = false;
                    warnings.Add("DroppedReference");
                    Anomaly(ReceiptAnomalyCodes.DroppedEvent, item.Kind, Cited(item, item.Refs), [item.Amount],
                        item.Kind is "Tendered" or "Change" ? "DuplicateEvent" : "UnsupportedEventKind", true);
                    break;
            }
            if (ok) covered.UnionWith(refs);
        }

        // The printed total cited by its label only: the single unused amount of the label's verified visual row or, without boxes,
        // of the next printed row holding nothing but that amount (flagged). Otherwise it stays missing and is reported, never rebuilt.
        // A total read from the adjacent row is a guess of position: it is no evidence for any line (none stays Verified).
        var totalGuessed = false;
        if (pendingTotal is { } pending)
        {
            if (!facts.ContainsKey("Total") && RowAmount(pending.Refs, total: true, pending.Fact.Token) is { } recovered)
            {
                facts["Total"] = (recovered.Refs, recovered.Token);
                covered.UnionWith(recovered.Refs);
                warnings.Add(recovered.Warning);
                totalGuessed = recovered.Warning == ReceiptExtractionWarnings.TotalFromAdjacentRow;
            }
            else
            {
                warnings.Add("DroppedReference");
                Anomaly(ReceiptAnomalyCodes.DroppedField, "Total", pending.Fact.Refs, [pending.Fact.Token], pending.Reason, pending.Fact.Token is not null);
            }
        }
        if (facts.TryGetValue("Total", out var totalRow)) barriers.AddRange(totalRow.Refs.Select(id => evidence.Fragments[id].Order));

        // Spatial check (ADR-36, rule spatial-v1) of every accepted economic association, cited explicitly or recovered: amounts,
        // payments, the printed total and the optional quantity, unit price and VAT rate. A token printed where it cannot belong to
        // its rows is a conflict, rejected even when the totals reconcile (reconciling is not being right); an association the
        // geometry cannot confirm is kept and flagged. The interpreter's prompt plays no part in this check.
        if (totalRow.Token is { } totalToken) claims.Add(new Claim("Total", totalRow.Refs, totalToken));
        foreach (var claim in claims.Where(claim => claim.Amount is not null)) claim.Outcome = Check(claim, claim.Amount!);
        // Crossed order (pairs including a claim that already conflicts): each claim of the pair whose amount is not printed on a
        // row of its own text (verified only by stacking, or unverified) conflicts too. An amount on its own row is never demoted.
        var ordered = claims.Where(claim => claim.Economic && claim.Amount is not null).ToArray();
        for (var first = 0; first < ordered.Length; first++)
        for (var second = first + 1; second < ordered.Length; second++)
        {
            var (a, b) = (ordered[first], ordered[second]);
            if (!ReceiptSpatialRules.Crossed(Anchor(a), evidence.Fragments[a.Amount!.FragmentId], Anchor(b), evidence.Fragments[b.Amount!.FragmentId]))
                continue;
            foreach (var crossed in new[] { a, b }.Where(claim => claim.Outcome.Association != AiAmountAssociation.Conflict && !claim.Outcome.OnOwnRow))
                crossed.Outcome = new(AiAmountAssociation.Conflict, ReceiptSpatialRules.CrossedAmountOrder);
        }
        // The same printed row cited by two purchase or adjustment events (B1 c): which one it belongs to is not known. Both keep
        // their amounts, neither is Verified, and each is reported with its own rows (linked to its line).
        var economicClaims = claims.Where(claim => claim.Line is not null || claim.Adjustment is not null).ToArray();
        foreach (var claim in economicClaims)
        {
            if (!economicClaims.Any(other => !ReferenceEquals(other, claim) && other.Refs.Intersect(claim.Refs, StringComparer.Ordinal).Any()))
                continue;
            claim.Shared = true;
            Anomaly(ReceiptAnomalyCodes.AmountAssociationConflict, claim.Kind, claim.Refs, [claim.Amount?.Id], ReceiptAnomalyReasons.RowCitedByTwoEvents,
                false);
        }
        foreach (var claim in claims)
        {
            var association = claim.Amount is null ? AiAmountAssociation.Unverified : claim.Outcome.Association;
            if (claim.Amount is not null && association == AiAmountAssociation.Unverified)
                warnings.Add(ReceiptExtractionWarnings.AmountAssociationUnverified);
            if (association == AiAmountAssociation.Conflict)
            {
                // The printed row stays (a line keeps its row with a null amount); the amount is never counted.
                Anomaly(ReceiptAnomalyCodes.AmountAssociationConflict, claim.Kind, claim.Refs, [claim.Amount!.Id], claim.Outcome.Reason!, false);
                if (claim.Line is { } index)
                    lines[index] = lines[index] with
                    {
                        LineAmount = null, Quantity = null, QuantitySource = "Unknown", UnitPrice = null, UnitPriceSource = "Unknown"
                    };
                else if (claim.Adjustment is { } adjustment) adjustments.Remove(adjustment);
                else if (claim.Payment)
                {
                    applied.RemoveAll(payment => ReferenceEquals(payment.Refs, claim.Refs));
                    if (tendered is { } cashGiven && ReferenceEquals(cashGiven.Refs, claim.Refs)) tendered = null;
                    if (change is { } cashBack && ReferenceEquals(cashBack.Refs, claim.Refs)) change = null;
                }
                else facts.Remove("Total");
                claim.Amount = null;
            }
            if (claim.Line is not { } line) continue;
            // Optional fields printed outside the rows of their event are dropped alone (the line and its amount stay).
            if (lines[line].Quantity is not null && (Conflicting(claim, claim.Quantity) || Conflicting(claim, claim.UnitPrice)))
            {
                foreach (var (field, token) in new[] { ("Quantity", claim.Quantity), ("UnitPrice", claim.UnitPrice) })
                    if (Conflicting(claim, token))
                        Anomaly(ReceiptAnomalyCodes.DroppedField, $"{claim.Kind}.{field}", claim.Refs, [token!.Id], ReceiptAnomalyReasons.SpatialConflict, false);
                lines[line] = lines[line] with { Quantity = null, QuantitySource = "Unknown", UnitPrice = null, UnitPriceSource = "Unknown" };
                claim.OptionalConflict = true;
            }
            if (lines[line].VatRate is not null && Conflicting(claim, claim.Rate))
            {
                Anomaly(ReceiptAnomalyCodes.DroppedField, $"{claim.Kind}.VatRate", claim.Refs, [claim.Rate!.Id], ReceiptAnomalyReasons.SpatialConflict, false);
                lines[line] = lines[line] with { VatRate = null };
                claim.OptionalConflict = true;
            }
            // A line that lost a field to the spatial check is not confirmed as a whole: Verified becomes Unverified. So is a line
            // whose row is cited by another event, a line whose rows were read with a contested amount (tile merge, transcriber
            // text), every line when the total was only guessed from the adjacent row, and a stacked amount whose row opens with a
            // description of its own (EVR3, risk A: see DescribedAmountRow).
            if ((claim.OptionalConflict || claim.Shared || claim.WidenedAmount || totalGuessed || claim.Refs.Any(EconomicReadConflict) ||
                 DescribedAmountRow(claim)) &&
                association == AiAmountAssociation.Verified)
            {
                association = AiAmountAssociation.Unverified;
                warnings.Add(ReceiptExtractionWarnings.AmountAssociationUnverified);
            }
            lines[line] = lines[line] with { AmountAssociation = association.ToString() };
        }

        // Every printed payment amount the answer named settles coverage, counted or not: it is printed and accounted for.
        var printedPayments = applied.Select(payment => payment.Amount)
            .Concat(new[] { tendered?.Amount, change?.Amount }.OfType<decimal>()).ToArray();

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
        foreach (var (kind, refs, amount, quantity) in claims.Where(claim => claim.Economic)
                     .Select(claim => (claim.Kind, claim.Refs, claim.Amount, claim.Quantity)))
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
        // ADR-36 (D5): nor is a row whose visual row prints an amount nothing cites (the price column read as a separate box), or a
        // table row with digits beyond its description cell: an economic row read as a note is reported, never reclassified.
        var citedEconomically = answer.Facts.SelectMany(fact => fact.Refs)
            .Concat(answer.Events.Where(item => item.Kind != "Note").SelectMany(item => item.Refs))
            .Select(Canonical).ToHashSet(StringComparer.Ordinal);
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
                else if (AmountBesideNote(evidence.Fragments[id]) is { } beside)
                {
                    Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Note", [id, beside.FragmentId], [beside.Id],
                        ReceiptAnomalyReasons.EconomicRowAsNote, false);
                    covered.Add(id);
                }
                else if (evidence.Fragments[id] is { Role: AiLayoutRole.TableRow, Cells: { Count: > 1 } cells } &&
                         cells.Skip(1).Any(cell => cell.Any(char.IsAsciiDigit)))
                {
                    var numeric = tokensByFragment[id].LastOrDefault(token => token.Form is "money" or "decimal" or "integer" or "rate");
                    Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Note", [id], [numeric?.Id], ReceiptAnomalyReasons.EconomicRowAsNote, false,
                        anyForm: true);
                    covered.Add(id);
                }
                else if (StackedAmountBeside(evidence.Fragments[id]) is { } stacked)
                {
                    // Round 2 (mn3, D5): a note surely on the visual row of an accepted amount that is not printed beside its own
                    // event's text (stacked) may be that amount's description: reported, never attached.
                    Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Note", [id, stacked.FragmentId], [stacked.Id],
                        ReceiptAnomalyReasons.EconomicRowAsNote, false);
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

        // Disagreements found while reading a row (ADR-36 §3, §7) are never dropped: two tile reads with different amounts, or the
        // same row read twice, are a TileMergeConflict; a transcriber text disagreeing with its cells (or printing an amount they
        // lack) an uncovered amount; a non-economic tile read disagreement, or a transcriber text differing from its cells in words
        // only, a warning (the cells are canonical, no amount differs). The alternative read stays on the fragment. A line citing a
        // row read with a contested amount is never Verified (see EconomicReadConflict); the anomaly names that row, so the mapper
        // links it to the line.
        foreach (var fragment in evidence.Fragments.Values)
        {
            foreach (var code in (fragment.Conflicts ?? []).Select(conflict => conflict.Code).Distinct(StringComparer.Ordinal))
            {
                switch (code)
                {
                    case AiEvidenceConflictCodes.TileEconomicDisagreement or AiEvidenceConflictCodes.TileRowDuplicated:
                        Anomaly(ReceiptAnomalyCodes.TileMergeConflict, "Unknown", [fragment.Id], [], code, true);
                        break;
                    case AiEvidenceConflictCodes.AmountOnlyInText:
                        Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Unknown", [fragment.Id], [], code, true);
                        break;
                    case AiEvidenceConflictCodes.TextCellsDisagree:
                        warnings.Add(ReceiptExtractionWarnings.TextCellsDisagree);
                        break;
                    case AiEvidenceConflictCodes.TileReadDisagreement:
                        warnings.Add(ReceiptExtractionWarnings.TileReadDisagreement);
                        break;
                }
            }
        }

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
        var moneyByFragment = evidence.Tokens.Values.Where(token => token.Form == "money" && token.Value is not null and not 0m)
            .ToLookup(token => token.FragmentId, StringComparer.Ordinal);

        // An informational row printed before the total (M2, same principle as D5 for notes) that prints an amount other than a
        // settled one (total, payment) or the running subtotal of the lines and adjustments above it may be an economic row read as
        // information. A single such amount is visible to the reconciliation (due and declared total differ); amounts that cancel
        // out (a gift and its discount) would vanish while the total still reconciles: those are reported. An amount the ledger
        // can see (loyalty points, savings summary) stays informational.
        decimal SubtotalBefore(int order)
            => lines.Where(line => line.LineAmount is not null && line.FragmentIds.Max(id => evidence.Fragments[id].Order) < order)
                   .Sum(line => decimal.Parse(line.LineAmount!, CultureInfo.InvariantCulture)) +
               adjustments.Where(adjustment => adjustment.Amount is not null && adjustment.FragmentIds.Max(id => evidence.Fragments[id].Order) < order)
                   .Sum(adjustment => decimal.Parse(adjustment.Amount!, CultureInfo.InvariantCulture));
        var informational = new List<(string[] Refs, EvidenceToken Token)>();
        foreach (var refs in infos)
        {
            var first = refs.Min(id => evidence.Fragments[id].Order);
            if (first > totalOrder) continue;
            var subtotal = SubtotalBefore(first);
            var economic = refs.SelectMany(id => moneyByFragment[id])
                .FirstOrDefault(token => !settled.Contains(token.Value!.Value) && token.Value != subtotal);
            if (economic is not null) informational.Add((refs, economic));
        }
        // The amounts that would explain the reconciliation are economic candidates (round 2, mn4: any subset, not only pairs):
        // a subset of two or more cancelling out (invisible to it), or a non-empty subset equal to the gap between the declared total
        // and the lines and adjustments (the missing rows). Bounded: beyond MaxInformationalSubset amounts every one is reported.
        var gap = totalOrder is not null && totalFact.Token?.Value is { } declared
            ? declared - SubtotalBefore(int.MaxValue) : (decimal?)null;
        var economicInfo = new HashSet<int>();
        if (informational.Count > MaxInformationalSubset) economicInfo.UnionWith(Enumerable.Range(0, informational.Count));
        else
            for (var mask = 1; mask < 1 << informational.Count; mask++)
            {
                var members = Enumerable.Range(0, informational.Count).Where(index => (mask & (1 << index)) != 0).ToArray();
                var sum = members.Sum(index => informational[index].Token.Value!.Value);
                if ((members.Length > 1 && sum == 0m) || (gap is { } missing and not 0m && sum == missing)) economicInfo.UnionWith(members);
            }
        foreach (var index in economicInfo.Order())
            Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Info", informational[index].Refs, [informational[index].Token.Id],
                ReceiptAnomalyReasons.EconomicRowAsInfo, false);

        // Accepted amounts and whether each is printed beside its own text (for the uncited text on its row, below).
        // Totals and payments included (round 3): an uncited text on their row is reported too.
        var acceptedAmounts = claims.Where(claim => claim.Amount is not null)
            .Select(claim => (Row: evidence.Fragments[claim.Amount!.FragmentId], claim.Outcome.OnOwnRow)).ToArray();
        var namedByAnomaly = anomalies.SelectMany(anomaly => anomaly.FragmentIds).ToHashSet(StringComparer.Ordinal);
        foreach (var fragment in evidence.Fragments.Values)
        {
            if (covered.Contains(fragment.Id) || namedByAnomaly.Contains(fragment.Id)) continue;
            var open = moneyByFragment[fragment.Id].FirstOrDefault(token => !settled.Contains(token.Value!.Value));
            if (open is not null)
                Anomaly(ReceiptAnomalyCodes.UncoveredAmount, "Unknown", [fragment.Id], [open.Id], "UncoveredPrintedAmount", true);
            else if (!moneyByFragment[fragment.Id].Any() && !(fragment.Order > totalOrder) && LooksLikePurchaseRow(fragment, out var numericId))
                Anomaly(ReceiptAnomalyCodes.UncitedRow, "Unknown", [fragment.Id], [numericId], "UnreadAmountInPrintedRow", false, anyForm: true);
            else if (fragment.Text.Any(char.IsLetter))
            {
                // B1 (d): uncited text on the visual row of an accepted amount is never dropped silently. When that amount is not
                // printed beside its own text (stacked, or an amount-only row) the row may be the amount's real owner: reported.
                // Beside its own text, or when the row is only possibly shared, it is a warning.
                var rows = acceptedAmounts.Where(amount => ReceiptSpatialRules.HasPosition(amount.Row))
                    .Select(amount => (Same: ReceiptSpatialRules.SameRow(fragment, amount.Row), amount.OnOwnRow)).ToArray();
                if (rows.Any(row => row.Same == true && !row.OnOwnRow))
                    Anomaly(ReceiptAnomalyCodes.UncitedRow, "Unknown", [fragment.Id], [], ReceiptAnomalyReasons.UncitedTextOnAmountRow, false);
                else if (ReceiptSpatialRules.HasPosition(fragment) && rows.Any(row => row.Same != false))
                    warnings.Add(ReceiptExtractionWarnings.UncitedTextOnAmountRow);
            }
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
        EvidenceToken? Fact(string kind) => facts.GetValueOrDefault(kind).Token;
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
            evidence.Fragments.Values.Select(fragment => fragment.ToWireFragment(geometry.PageIndex, geometry.Id)).ToArray(),
            lines, adjustments, payments, warnings.ToArray(), anomalies.ToArray(), ReceiptSpatialRules.Version);

        // Records printed content that was not accepted. The raw printed text is that of the cited IDs that exist, or, when none
        // exists, of the fragments the named tokens are printed in. The amount is the named money token printed in that text,
        // else (when asked) the last printed amount of it. anyForm: the named token is shown whatever its form (an unreadable
        // price such as "0,0" is not a money token but is what the owner needs to see).
        void Anomaly(string code, string kind, IReadOnlyList<string> cited, IEnumerable<string?> tokenIds, string reason, bool amountFallback,
            bool anyForm = false)
        {
            var tokens = tokenIds.Select(id => id is null ? null : evidence.Tokens.GetValueOrDefault(Canonical(id))).OfType<EvidenceToken>().ToArray();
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
        bool LooksLikePurchaseRow(EvidenceLine fragment, out string? amountToken)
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
        EvidenceToken? Optional(AiReceiptEventRef item, string[] refs, string field, string? id, string[] forms)
        {
            var token = Resolve(id, refs, forms);
            if (id is not null && token is null)
                Anomaly(ReceiptAnomalyCodes.DroppedField, $"{item.Kind}.{field}", refs, [id], failure, false);
            return token;
        }

        // spatial-v1 for an optional field (quantity, unit price, VAT rate) printed in a cited fragment other than the amount's: the
        // token's row is checked against the event's other rows and the rows every other fact or event cites. A conflict (the token
        // lies on, or beyond, another fact's or event's row) drops the field with SpatialConflict; when another fact or event cites
        // the token's fragment, that fragment leaves the event and its token is released (that row and its text belong there).
        // Geometry only: the interpreter's prompt plays no part.
        (EvidenceToken? Token, string[] Refs, bool Conflict) ForeignOptional(AiReceiptEventRef item, string[] refs, EvidenceToken? amount,
            string field, EvidenceToken? token, bool conflict)
        {
            if (token is null || token.FragmentId == amount?.FragmentId) return (token, refs, conflict);
            var own = refs.Where(id => id != token.FragmentId).Select(id => evidence.Fragments[id]).ToArray();
            if (own.Length == 0) return (token, refs, conflict);
            // Printed in a row that already left the event (dropped for another field): dropped with it.
            var foreign = !refs.Contains(token.FragmentId);
            var elsewhere = answer.Facts.SelectMany(fact => fact.Refs)
                .Concat(answer.Events.Where(other => !ReferenceEquals(other, item)).SelectMany(other => other.Refs))
                .Select(Canonical).Where(evidence.Fragments.ContainsKey).ToHashSet(StringComparer.Ordinal);
            var others = elsewhere.Where(id => id == token.FragmentId || !refs.Contains(id)).Select(id => evidence.Fragments[id]).ToArray();
            if (!foreign && ReceiptSpatialRules.Assess(evidence.Fragments[token.FragmentId], own, others).Association != AiAmountAssociation.Conflict)
                return (token, refs, conflict);
            Anomaly(ReceiptAnomalyCodes.DroppedField, $"{item.Kind}.{field}", refs, [token.Id], ReceiptAnomalyReasons.SpatialConflict, false);
            // The row that leaves the event returns its token to the fact or event citing it; a row that stays keeps its token
            // accounted for by the anomaly above (never reported twice).
            if (!foreign && elsewhere.Contains(token.FragmentId))
            {
                used.Remove(token.Id);
                refs = own.Select(fragment => fragment.Id).ToArray();
            }
            else if (foreign) used.Remove(token.Id);
            return (null, refs, true);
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
                     refs.Any(cited => ReceiptSpatialRules.NominalSameRow(evidence.Fragments[cited], evidence.Fragments[id]))))
                .Distinct(StringComparer.Ordinal).ToArray();
            if (extra.Length == 0) return refs;
            warnings.Add("WidenedReference");
            return refs.Concat(extra).OrderBy(id => evidence.Fragments[id].Order).ToArray();
        }

        bool PrintsMoney(string[] refs) => refs.Any(id => tokensByFragment[id].Any(token => token.Form == "money"));

        // The money token the answer names as the total when it belongs to a payment: an applied payment or tender of the answer
        // names it as its amount and cites its row, and that row's own printed label names one payment method and no total
        // ("PAGAMENTO ELETTRONICO 24,49"). Printed words and references only; amounts never decide. Any other case (a row naming a
        // total, "TOTALE CARTA 24,49", an amount box without label, no payment naming the token) is not one: the total keeps it.
        EvidenceToken? PaymentRowToken(string? id)
        {
            if (id is null || !evidence.Tokens.TryGetValue(Canonical(id), out var token) || token.Form != "money") return null;
            var label = evidence.Fragments[token.FragmentId].Text.ToUpperInvariant();
            if (PaymentLabel.MethodOf(label) is null || PaymentLabel.NamesTotal(label)) return null;
            return answer.Events.Any(item => item.Kind is "AppliedPayment" or "Tendered" && item.Amount is { } amount &&
                Canonical(amount) == token.Id && Refs(item.Refs) is { } cited && cited.Contains(token.FragmentId)) ? token : null;
        }

        // The amount of the total's own row, when the total named a payment's amount (PaymentRowToken): among the other rows the
        // total cites, those whose printed label names a total and no payment method ("TOTALE COMPLESSIVO 24,49") and that no event
        // of the answer cites print exactly one money token, unused and of the value the total named. Never a payment summary
        // ("IMPORTO PAGATO" names no total), never a row an event claims, never a value the interpreter did not name.
        EvidenceToken? TotalRowToken(string[] rows, EvidenceToken named)
        {
            var printed = rows.Where(id =>
                {
                    var label = evidence.Fragments[id].Text.ToUpperInvariant();
                    return PaymentLabel.NamesTotal(label) && PaymentLabel.MethodOf(label) is null &&
                        !answer.Events.Any(item => Refs(item.Refs) is { } cited && cited.Contains(id));
                })
                .SelectMany(id => tokensByFragment[id].Where(token => token.Form == "money")).ToArray();
            return printed is [var only] && only.Value is not null && only.Value == named.Value && !used.Contains(only.Id) ? only : null;
        }

        // Recovery of the amount of an event or of the printed total whose cited rows print no amount (description or label only):
        // the single unused money token of the uncited fragments on the verified visual row of a cited fragment, when no uncited
        // fragment that may lie on that row (depending on the box tolerance) prints another one. For the total only, when the
        // positions are unknown: the next printed fragment, uncited, printing that single amount and at most a currency sign.
        // Deterministic, never invented, always flagged; the spatial check still runs on the result. When the interpreter named a
        // printed token of another value (outside the rows it may reach), the row's amount would contradict its reading: nothing is
        // recovered and the missing amount is reported (a row read with another row's price is flagged, never "corrected").
        (string[] Refs, EvidenceToken Token, string Warning)? RowAmount(string[] refs, bool total, string? named)
        {
            if (PrintsMoney(refs)) return null;
            bool Free(EvidenceToken token) => token.Form == "money" && token.Value is not null && !used.Contains(token.Id);
            var cited = refs.Select(id => evidence.Fragments[id]).ToArray();
            var candidates = evidence.Fragments.Values.Where(fragment => !refs.Contains(fragment.Id) && !citedByAnswer.Contains(fragment.Id))
                .ToArray();
            var (verified, possible) = ReceiptSpatialRules.RowNeighbours(cited, candidates);
            var sure = verified.SelectMany(fragment => tokensByFragment[fragment.Id].Where(Free)).ToArray();
            var ambiguous = possible.Any(fragment => tokensByFragment[fragment.Id].Any(Free));
            EvidenceToken? found = null;
            var warning = ReceiptExtractionWarnings.AmountFromVisualRow;
            if (sure.Length == 1 && !ambiguous) found = sure[0];
            else if (total && sure.Length == 0 && !ambiguous)
            {
                var nextOrder = cited.Max(fragment => fragment.Order) + 1;
                var next = candidates.FirstOrDefault(fragment => fragment.Order == nextOrder);
                // A footer read column by column (labels, then values) puts the value of the FIRST label after the last one: when
                // the label follows another text-only row and the value is followed by another amount-only row, the adjacent value
                // belongs to nobody in particular and is not taken (m2).
                var before = evidence.Fragments.Values.FirstOrDefault(fragment => fragment.Order == cited.Min(row => row.Order) - 1);
                var afterNext = evidence.Fragments.Values.FirstOrDefault(fragment => fragment.Order == nextOrder + 1);
                var columnWise = before is not null && !PrintsMoney([before.Id]) && before.Text.Any(char.IsLetter) &&
                    afterNext is not null && AmountOnly(afterNext) is not null;
                if (next is not null && !columnWise && (!cited.Any(ReceiptSpatialRules.HasPosition) || !ReceiptSpatialRules.HasPosition(next)) &&
                    AmountOnly(next) is { } alone && Free(alone))
                {
                    found = alone;
                    warning = ReceiptExtractionWarnings.TotalFromAdjacentRow;
                }
            }
            if (found is null) return null;
            if (named is not null && evidence.Tokens.TryGetValue(Canonical(named), out var other) && other.Value != found.Value) return null;
            if (!used.Add(found.Id)) return null;
            return (refs.Append(found.FragmentId).OrderBy(id => evidence.Fragments[id].Order).ToArray(), found, warning);
        }

        // The single money token of a fragment printing nothing else but currency signs and punctuation.
        EvidenceToken? AmountOnly(EvidenceLine fragment)
        {
            var tokens = tokensByFragment[fragment.Id].ToArray();
            if (tokens.Count(token => token.Form == "money") != 1 || tokens.Any(token => token.Form is not ("money" or "currency"))) return null;
            var rest = tokens.Aggregate(fragment.Text, (text, token) =>
            {
                var at = text.IndexOf(token.Printed, StringComparison.Ordinal);
                return at < 0 ? text : text.Remove(at, token.Printed.Length);
            });
            return rest.Any(char.IsLetterOrDigit) ? null : tokens.Single(token => token.Form == "money");
        }

        // The spatial outcome of a token for a claim: its own other rows against the rows of the other accepted claims (payments
        // are not checked against each other: tender, change and repeated payment sections share rows legitimately) and against
        // every other printed line with content that no accepted claim cites (B1 a: an uncited description on the token's row, or
        // between the token and its own rows, means the amount may be that row's).
        ReceiptSpatialRules.Outcome Check(Claim claim, EvidenceToken token)
        {
            var own = claim.Refs.Where(id => id != token.FragmentId).Select(id => evidence.Fragments[id]).ToArray();
            var others = claims.Where(other => !ReferenceEquals(other, claim) && !(claim.Payment && other.Payment))
                .SelectMany(other => other.Refs).Where(id => id == token.FragmentId || !claim.Refs.Contains(id))
                .Distinct(StringComparer.Ordinal).Select(id => evidence.Fragments[id]).ToArray();
            var line = evidence.Fragments[token.FragmentId];
            return ReceiptSpatialRules.Assess(line, own, others, Strangers(line, own), AmountOnly(line) is not null || !HasOwnText(line),
                document: !claim.Economic);
        }

        // Every other printed line with content that no accepted claim cites, placed by position or, without one, by print order.
        EvidenceLine[] Strangers(EvidenceLine line, IEnumerable<EvidenceLine> own)
        {
            var cited = claims.SelectMany(claim => claim.Refs).ToHashSet(StringComparer.Ordinal);
            return evidence.Fragments.Values.Where(fragment => !cited.Contains(fragment.Id) && fragment.Id != line.Id &&
                fragment.Text.Any(char.IsLetterOrDigit) && (ReceiptSpatialRules.HasPosition(fragment) || NearInPrint(fragment, line, own))).ToArray();
        }

        // The cited rows of a fact or event with the label it adopted (round 4), in print order.
        string[]? WithLabel(object source, string[]? refs)
            => refs is not null && adoptedLabels.TryGetValue(source, out var label)
                ? refs.Append(label).OrderBy(id => evidence.Fragments[id].Order).ToArray() : refs;

        IReadOnlyList<string> Cited(object source, IReadOnlyList<string> refs)
            => adoptedLabels.TryGetValue(source, out var label) ? [.. refs, label] : refs;

        // Round 3, run before every rule in round 4 (m1): the printed total and each payment, tender or change cited by its amount box
        // alone, in answer order, takes the label AdoptableLabel finds; the label is then cited (never another event's widening).
        void AdoptLabels()
        {
            var economic = answer.Facts.Where(fact => fact.Kind == "Total")
                .Select(fact => (Source: (object)fact, fact.Kind, fact.Refs, Token: fact.Token))
                .Concat(answer.Events.Where(item => item.Kind is not ("Note" or "Info"))
                    .Select(item => (Source: (object)item, item.Kind, item.Refs, Token: item.Amount)))
                .ToArray();
            int[] Orders(IEnumerable<string> ids) => ids.Select(Canonical).Where(evidence.Fragments.ContainsKey)
                .Select(id => evidence.Fragments[id].Order).ToArray();
            var purchaseEnd = Orders(answer.Events.Where(item => PurchaseKinds.Contains(item.Kind)).SelectMany(item => item.Refs))
                .DefaultIfEmpty(int.MinValue).Max();
            var paymentRows = Orders(answer.Events.Where(item => item.Kind is "AppliedPayment" or "Tendered" or "Change").SelectMany(item => item.Refs));
            var totalRows = Orders(answer.Facts.Where(fact => fact.Kind == "Total").SelectMany(fact => fact.Token is { } id &&
                evidence.Tokens.TryGetValue(Canonical(id), out var printed) ? fact.Refs.Append(printed.FragmentId) : fact.Refs));
            // Round 5: what the answer's own events say the total is. The purchase lines and adjustments it cites (null when any lacks
            // a readable printed amount, or an Unknown event is cited) and what its payments pay (applied and tendered less change;
            // null when any lacks one). Read from the cited tokens only: no line or payment is accepted or upgraded here.
            decimal? Sum(IEnumerable<AiReceiptEventRef> events, Func<AiReceiptEventRef, decimal> sign)
            {
                var sum = 0m;
                foreach (var item in events)
                {
                    if (item.Amount is not { } id || !evidence.Tokens.TryGetValue(Canonical(id), out var printed) || printed.Form != "money" ||
                        printed.Value is not { } amount)
                        return null;
                    sum += sign(item) * amount;
                }
                return sum;
            }
            var linesDue = answer.Events.Any(item => item.Kind == "Unknown") ? null
                : Sum(answer.Events.Where(item => PurchaseKinds.Contains(item.Kind) || item.Kind is "Discount" or "Rounding"), _ => 1m);
            var payers = answer.Events.Where(item => item.Kind is "AppliedPayment" or "Tendered" or "Change").ToArray();
            var paid = payers.Length == 0 ? null : Sum(payers, item => item.Kind == "Change" ? -1m : 1m);
            // EVR3 (risk B): the printed total the answer names, when it names a readable money token that is not a payment's own
            // amount (PaymentRowToken): a payment never confirms a total read from itself.
            var statedTotal = answer.Facts.Where(fact => fact.Kind == "Total").Select(fact => fact.Token is { } id &&
                evidence.Tokens.TryGetValue(Canonical(id), out var printed) && printed.Form == "money" && PaymentRowToken(id) is null
                    ? printed.Value : null).FirstOrDefault();
            foreach (var (source, kind, cited, tokenId) in economic.Where(entry => entry.Kind is "Total" or "AppliedPayment" or "Tendered" or "Change"))
            {
                if (AdoptableLabel(source, kind, cited, tokenId) is not { } label) continue;
                adoptedLabels[source] = label.Id;
                citedByAnswer.Add(label.Id);
                warnings.Add(ReceiptExtractionWarnings.LabelFromVisualRow);
            }

            // The label of a total or payment cited by its amount box alone (the box prints that amount and nothing else), when:
            // - print order (round 4, m2): the amount is printed after every purchase row the answer cites; a payment after the
            //   rows of the printed total; a total with no amount nothing cites between it and the next payment row (or the end),
            //   unless the answer confirms it twice (round 5, see above): an article's amount box cited as a payment or as the total
            //   is never given the article's description;
            // - confirmation (EVR3, risk B): the cited payments (printed after the total) pay exactly the cited total. Otherwise the
            //   amount stays Unverified and the label row is reported: the receipt goes to review, never a silent reconciliation;
            // - exactly one text box nothing in the answer cites is surely on the amount's visual row and prints no amount, and
            //   nothing else may share that row (no row of another fact or event, no other uncited text, no uncertain position).
            EvidenceLine? AdoptableLabel(object source, string kind, IReadOnlyList<string> cited, string? tokenId)
            {
                if (Refs(cited) is not [var only] || tokenId is null || !evidence.Tokens.TryGetValue(Canonical(tokenId), out var token) ||
                    token.FragmentId != only)
                    return null;
                var line = evidence.Fragments[only];
                if (!ReceiptSpatialRules.HasPosition(line) || AmountOnly(line) is null || line.Order <= purchaseEnd) return null;
                if (kind == "Total")
                {
                    // EVR3 (risk B): a total cited by its amount box alone may be the last article's amount (a receipt cropped above
                    // its total): it takes the label only when cited payments, all printed after it, pay exactly that amount.
                    if (token.Value is not { } stated || paid != stated || paymentRows.Any(order => order <= line.Order)) return null;
                    var next = paymentRows.Where(order => order > line.Order).DefaultIfEmpty(int.MaxValue).Min();
                    // Round 5: an uncited amount there (a payment summary row the answer skipped) does not block a total confirmed twice
                    // by the answer: equal to its purchase lines and adjustments and to what its payments pay (checked above).
                    if (linesDue != stated && evidence.Fragments.Values.Any(fragment => fragment.Order > line.Order && fragment.Order < next &&
                            !citedByAnswer.Contains(fragment.Id) && tokensByFragment[fragment.Id].Any(printed => printed.Form == "money")))
                        return null;
                }
                // A payment, tender or change: printed after the rows of a cited total (round 4) whose amount the cited payments pay
                // exactly (EVR3, risk B: without a cited total, an article's amount box read as a payment is never given its label).
                else if (totalRows.Length == 0 || line.Order <= totalRows.Max() || statedTotal is not { } due || paid != due) return null;
                var otherRows = economic.Where(entry => !ReferenceEquals(entry.Source, source))
                    .SelectMany(entry => entry.Refs.Select(Canonical).Concat(Cited(entry.Source, []))).Where(evidence.Fragments.ContainsKey)
                    .Distinct(StringComparer.Ordinal).Select(id => evidence.Fragments[id]);
                if (otherRows.Any(other => ReceiptSpatialRules.SameRow(other, line) != false)) return null;
                var texts = evidence.Fragments.Values.Where(fragment => fragment.Id != line.Id && !citedByAnswer.Contains(fragment.Id) &&
                    fragment.Text.Any(char.IsLetterOrDigit) && (ReceiptSpatialRules.HasPosition(fragment) || NearInPrint(fragment, line, []))).ToArray();
                var onRow = texts.Where(fragment => ReceiptSpatialRules.SameRow(fragment, line) == true).ToArray();
                if (onRow.Length != 1 || texts.Any(fragment => ReceiptSpatialRules.SameRow(fragment, line) is null)) return null;
                return tokensByFragment[onRow[0].Id].Any(printed => printed.Form == "money") ? null : onRow[0];
            }
        }

        // A text without a position can only be placed by print order (round 2, mn6): it matters when it is printed between the
        // token and one of the claim's own rows, or next to the token with no positioned row in between. A header far above,
        // separated from the amount by positioned rows, is not on its row.
        bool NearInPrint(EvidenceLine stranger, EvidenceLine line, IEnumerable<EvidenceLine> own)
        {
            if (own.Any(mine => Math.Min(mine.Order, line.Order) < stranger.Order && stranger.Order < Math.Max(mine.Order, line.Order)))
                return true;
            var (low, high) = (Math.Min(stranger.Order, line.Order), Math.Max(stranger.Order, line.Order));
            return !evidence.Fragments.Values.Any(fragment => fragment.Order > low && fragment.Order < high && ReceiptSpatialRules.HasPosition(fragment));
        }

        // EVR3 (risk A, client decision): an amount verified only by stacking (not on the row of the claim's first row) is ambiguous
        // when the claim cites two described rows: one on the amount's visual row and one off it, each opening with letters before
        // its first digit (an article's description). Either article may own the amount. A detail row opens with its numbers
        // ("2 x 0,60 1,20", "0,350 kg x 12,00 EUR/kg 4,20", a quantity row above the article) and keeps the stacking verdict.
        // Structure only (letters before digits), no vocabulary.
        bool DescribedAmountRow(Claim claim)
        {
            if (claim.Amount is null || claim.Outcome.OnOwnRow) return false;
            var row = evidence.Fragments[claim.Amount.FragmentId];
            var described = claim.Refs.Select(id => evidence.Fragments[id]).Where(OpensWithText)
                .ToLookup(fragment => fragment.Id == row.Id || ReceiptSpatialRules.SameRow(fragment, row) == true);
            return described[true].Any() && described[false].Any();
        }

        // The text printed before the first digit of a fragment (its whole text without one) holds a letter.
        static bool OpensWithText(EvidenceLine fragment)
            => fragment.Text.TakeWhile(character => !char.IsAsciiDigit(character)).Any(char.IsLetter);

        // A printed line has text of its own when something other than its numbers, dates and currency signs is a letter.
        bool HasOwnText(EvidenceLine fragment)
            => tokensByFragment[fragment.Id].Aggregate(fragment.Text, (text, token) =>
            {
                var at = text.IndexOf(token.Printed, StringComparison.Ordinal);
                return at < 0 ? text : text.Remove(at, token.Printed.Length);
            }).Any(char.IsLetter);

        // A row whose amount was read in conflict (ADR-36 §3, §7): two tile reads with different amounts or the row kept twice, a
        // transcriber text printing an amount the cells lack, or two tile reads that disagree on a row printing money.
        bool EconomicReadConflict(string id)
        {
            var fragment = evidence.Fragments[id];
            return (fragment.Conflicts ?? []).Any(conflict => conflict.Code switch
            {
                AiEvidenceConflictCodes.TileEconomicDisagreement or AiEvidenceConflictCodes.TileRowDuplicated or
                    AiEvidenceConflictCodes.AmountOnlyInText => true,
                AiEvidenceConflictCodes.TileReadDisagreement => tokensByFragment[id].Any(token => token.Form == "money") ||
                    ReceiptEvidence.Read(conflict.AlternativeText ?? "").Any(token => token.Form == "money"),
                _ => false,
            });
        }

        bool Conflicting(Claim claim, EvidenceToken? token) => token is not null && Check(claim, token).Association == AiAmountAssociation.Conflict;

        // The first positioned row of a claim other than its amount's, or the amount's row: the row the amount should follow.
        EvidenceLine Anchor(Claim claim) => claim.Refs.Where(id => id != claim.Amount!.FragmentId).Select(id => evidence.Fragments[id])
            .Where(ReceiptSpatialRules.HasPosition).OrderBy(fragment => fragment.Order).FirstOrDefault()
            ?? evidence.Fragments[claim.Amount!.FragmentId];

        // The accepted amount, not printed beside its own event's text, whose row a positioned note surely shares.
        EvidenceToken? StackedAmountBeside(EvidenceLine note)
            => !ReceiptSpatialRules.HasPosition(note) ? null
                : claims.Where(claim => claim.Economic && claim.Amount is not null && !claim.Outcome.OnOwnRow &&
                        !claim.Refs.Contains(note.Id) && ReceiptSpatialRules.SameRow(note, evidence.Fragments[claim.Amount.FragmentId]) == true)
                    .Select(claim => claim.Amount).FirstOrDefault();

        // An unused non-zero amount of an uncited fragment that is, or may be (both positions known), on the visual row of a note.
        EvidenceToken? AmountBesideNote(EvidenceLine note)
        {
            if (!ReceiptSpatialRules.HasPosition(note)) return null;
            return evidence.Fragments.Values
                .Where(fragment => fragment.Id != note.Id && !citedEconomically.Contains(fragment.Id) && ReceiptSpatialRules.HasPosition(fragment) &&
                                   ReceiptSpatialRules.SameRow(note, fragment) != false)
                .SelectMany(fragment => tokensByFragment[fragment.Id])
                .FirstOrDefault(token => token.Form == "money" && token.Value is not null and not 0m && !used.Contains(token.Id));
        }

        // The model sometimes cites the right rows of a line or discount but names the amount token of a later row (observed
        // live on long receipts). When the named token is printed outside the cited fragments and those fragments print exactly
        // one unused money token, that printed token is the amount: deterministic, never invented, flagged as a warning.
        // Payments, tender and change are excluded; any other case falls through to Resolve and its anomaly.
        EvidenceToken? CitedAmount(AiReceiptEventRef item, string[] refs)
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

        // A token must be listed, printed inside one of the cited fragments, of an allowed form and not already used.
        EvidenceToken? Resolve(string? id, string[]? refs, string[] forms)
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

        EvidenceToken? Reject(string reason)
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
    private static readonly Regex Total = new(@"\b(TOTAL[EI]?|TOT)\b", RegexOptions.CultureInvariant);
    private static readonly Regex DetailHeading = new(@"\bDETTAGLIO\s+(FORME\s+DI\s+)?PAGAMENT", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The single method the label names, or null when it names none or more than one.</summary>
    public static string? MethodOf(string upperLabel)
    {
        var named = Methods.Where(entry => entry.Words.IsMatch(upperLabel)).Select(entry => entry.Method).ToArray();
        return named.Length == 1 ? named[0] : null;
    }

    public static bool IsChange(string upperLabel) => Change.IsMatch(upperLabel);

    /// <summary>Whether the label names a total ("TOTALE", "TOT."): such a row is never read as a payment row only.</summary>
    public static bool NamesTotal(string upperLabel) => Total.IsMatch(upperLabel);

    public static bool IsDetailHeading(string text) => DetailHeading.IsMatch(text);
}
