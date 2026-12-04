using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>How the oracle cites an interpreter answer ("both" = description and amount fragments, "desc" = description only).</summary>
internal static class OracleModes
{
    public const string Both = "both";
    public const string Desc = "desc";
    public static readonly string[] All = [Both, Desc];
}

/// <summary>Deliberate misbehaviours of an otherwise ideal interpreter (custom regression cases).</summary>
[Flags]
internal enum OracleQuirk
{
    None = 0,
    /// <summary>The discount row is cited as a Note without amount instead of a Discount.</summary>
    DiscountAsNote = 1,
    /// <summary>Every Item answers amount = null (the model sees the price in the shown text but no token lists it).</summary>
    NullItemAmounts = 2,
    /// <summary>EVR1: the first Item row is skipped (no event at all).</summary>
    SkipFirstItem = 4,
    /// <summary>EVR1: the table header is cited as an Item with the first money token after it (the first item's price).</summary>
    HeaderAsItem = 8,
    /// <summary>EVR1: the first Item row is cited as an Info event (no amount) instead of an Item.</summary>
    FirstItemAsInfo = 16,
    /// <summary>EVR1: the second Item repeats the first Item's citation (same fragments, same amount token).</summary>
    DoubleCitation = 32,
    /// <summary>EVR1: the first Item takes the amount token printed on the second Item's row ("both" also cites that row).</summary>
    NeighbourAmount = 64,
}

/// <summary>
/// Deterministic stand-in for the ReceiptExtractor (receipt-interpret-v5). It reads ONLY what the real model reads (the prompt JSON:
/// fragment id, role, shown text and listed tokens; no boxes) plus the ground truth, and behaves like an ideal model limited by the
/// ID contract: it cites the amount token of a row whenever one with the printed price is listed anywhere, preferring the row's own
/// fragment, then the nearest following fragment. When no token lists the price it answers amount = null (a model may never write
/// values). "both" cites the description fragment AND the fragments of the cited tokens (the v5 instruction); "desc" cites only the
/// description fragment and relies on the assembler to reach the price. The oracle never reads geometry: whether a pairing it names is
/// spatially plausible is the assembler's job to verify.
/// </summary>
internal static class OracleInterpreter
{
    internal sealed record PromptToken(string Id, string Printed, string Form);
    internal sealed record PromptFragment(int Index, string Id, string? Role, string Text, PromptToken[] Tokens);

    /// <summary>Per truth row: what the oracle saw and decided (diagnostic detail of the matrix, never asserted).</summary>
    internal sealed record Decision(string Subject, string? DescFragment, string? AmountToken, string? AmountFragment, string Note);

    public static List<PromptFragment> ParsePrompt(string prompt)
    {
        using var json = JsonDocument.Parse(prompt);
        return json.RootElement.EnumerateArray().Select((item, index) => new PromptFragment(index, item.GetProperty("id").GetString()!,
            item.TryGetProperty("role", out var role) ? role.GetString() : null, item.GetProperty("text").GetString()!,
            item.GetProperty("tokens").EnumerateArray().Select(token => new PromptToken(token.GetProperty("id").GetString()!,
                token.GetProperty("printed").GetString()!, token.GetProperty("form").GetString()!)).ToArray())).ToList();
    }

    public static (string Json, List<Decision> Decisions) Answer(string prompt, Truth truth, string mode, OracleQuirk quirks = OracleQuirk.None)
    {
        var fragments = ParsePrompt(prompt);
        var usedTokens = new HashSet<string>(StringComparer.Ordinal);
        var usedDescriptions = new HashSet<string>(StringComparer.Ordinal);
        var decisions = new List<Decision>();
        var events = new JsonArray();
        var both = mode == OracleModes.Both;

        PromptFragment? FindLabel(string label) => fragments.FirstOrDefault(fragment => fragment.Role != "header" &&
            !usedDescriptions.Contains(fragment.Id) && Norm(fragment.Text).StartsWith(Norm(label), StringComparison.Ordinal));

        (PromptToken Token, PromptFragment Fragment)? FindToken(string printed, string[] forms, int near)
        {
            var own = fragments[near].Tokens.FirstOrDefault(token => token.Printed == printed && forms.Contains(token.Form) && !usedTokens.Contains(token.Id));
            if (own is not null) return (own, fragments[near]);
            foreach (var fragment in fragments.Where(fragment => fragment.Index != near)
                         .OrderBy(fragment => Math.Abs(fragment.Index - near)).ThenBy(fragment => fragment.Index < near ? 1 : 0))
            {
                var token = fragment.Tokens.FirstOrDefault(item => item.Printed == printed && forms.Contains(item.Form) && !usedTokens.Contains(item.Id));
                if (token is not null) return (token, fragment);
            }
            return null;
        }

        var firstItem = truth.Items.First(item => item.Kind == "Item");
        var secondItem = truth.Items.Where(item => item.Kind == "Item").Skip(1).First();
        (List<string> Refs, string? Amount)? firstCitation = null;
        if (quirks.HasFlag(OracleQuirk.HeaderAsItem) &&
            fragments.FirstOrDefault(fragment => fragment.Role == "header" || Norm(fragment.Text).StartsWith("DESCRIZIONE", StringComparison.Ordinal)) is { } header)
        {
            var stolen = FindToken(firstItem.Price, ["money"], header.Index);
            if (stolen is { } s) usedTokens.Add(s.Token.Id);
            var refs = new List<string> { header.Id };
            if (both && stolen is { } other && other.Fragment.Id != header.Id) refs.Add(other.Fragment.Id);
            decisions.Add(new("HEADER", header.Id, stolen?.Token.Id, stolen?.Fragment.Id, "table header cited as an Item (quirk)"));
            events.Add(Event("Item", refs, stolen?.Token.Id, null, null));
        }

        foreach (var item in truth.Items)
        {
            if (item == firstItem && quirks.HasFlag(OracleQuirk.SkipFirstItem))
            {
                decisions.Add(new(item.Desc, null, null, null, "row skipped (quirk)"));
                continue;
            }
            var desc = FindLabel(item.Desc);
            if (desc is null)
            {
                decisions.Add(new(item.Desc, null, null, null, "description fragment not found: row skipped"));
                continue;
            }
            usedDescriptions.Add(desc.Id);
            if (item.Kind == "Discount" && quirks.HasFlag(OracleQuirk.DiscountAsNote))
            {
                decisions.Add(new(item.Desc, desc.Id, null, null, "discount row cited as a Note"));
                events.Add(Event("Note", [desc.Id], null, null, null));
                continue;
            }
            if (item == firstItem && quirks.HasFlag(OracleQuirk.FirstItemAsInfo))
            {
                decisions.Add(new(item.Desc, desc.Id, null, null, "item row cited as Info (quirk)"));
                events.Add(Event("Info", [desc.Id], null, null, null));
                continue;
            }
            if (item == secondItem && quirks.HasFlag(OracleQuirk.DoubleCitation) && firstCitation is { } repeated)
            {
                decisions.Add(new(item.Desc, repeated.Refs[0], repeated.Amount, null, "repeats the first item's citation (quirk)"));
                events.Add(Event("Item", repeated.Refs, repeated.Amount, null, null));
                continue;
            }
            var nullAmount = item.Kind == "Item" && quirks.HasFlag(OracleQuirk.NullItemAmounts);
            var price = item == firstItem && quirks.HasFlag(OracleQuirk.NeighbourAmount) ? secondItem.Price : item.Price;
            var amount = nullAmount ? null : FindToken(price, ["money"], desc.Index);
            if (amount is { } a) usedTokens.Add(a.Token.Id);
            var vat = item.Vat is null ? null : FindToken(item.Vat, ["rate"], desc.Index);
            if (vat is { } v) usedTokens.Add(v.Token.Id);
            var refs = new List<string> { desc.Id };
            if (both)
            {
                if (amount is { } withAmount && !refs.Contains(withAmount.Fragment.Id)) refs.Add(withAmount.Fragment.Id);
                if (vat is { } withVat && !refs.Contains(withVat.Fragment.Id)) refs.Add(withVat.Fragment.Id);
            }
            decisions.Add(new(item.Desc, desc.Id, amount?.Token.Id, amount?.Fragment.Id,
                amount is null ? nullAmount ? "amount answered null (quirk)" : "no listed token with this price: amount null"
                    : amount.Value.Fragment.Id == desc.Id ? "amount token in the description fragment" : $"amount token in another fragment ({amount.Value.Fragment.Id})"));
            events.Add(Event(item.Kind, refs, amount?.Token.Id, vat?.Token.Id, null));
            if (item == firstItem) firstCitation = (refs, amount?.Token.Id);
        }

        JsonObject? AmountFact(TruthAmount fact, string subject, string kind, string? method)
        {
            var label = FindLabel(fact.Label);
            if (label is null)
            {
                decisions.Add(new(subject, null, null, null, "label fragment not found"));
                return null;
            }
            usedDescriptions.Add(label.Id);
            var token = FindToken(fact.Amount, ["money"], label.Index);
            if (token is { } t) usedTokens.Add(t.Token.Id);
            var refs = new List<string> { label.Id };
            if (both && token is { } other && other.Fragment.Id != label.Id) refs.Add(other.Fragment.Id);
            decisions.Add(new(subject, label.Id, token?.Token.Id, token?.Fragment.Id,
                token is null ? "no listed token" : token.Value.Fragment.Id == label.Id ? "token in the label fragment" : $"token in another fragment ({token.Value.Fragment.Id})"));
            if (kind == "fact") return new JsonObject { ["refs"] = Refs(refs), ["token"] = token?.Token.Id };
            events.Add(Event(kind, refs, kind == "Info" ? null : token?.Token.Id, null, method));
            return null;
        }

        var total = AmountFact(truth.Total, "TOTAL", "fact", null);
        foreach (var info in truth.Info) AmountFact(info, "INFO " + info.Label, "Info", null);
        AmountFact(truth.Payment, "PAYMENT", "AppliedPayment", truth.PaymentMethod);

        JsonObject? TokenFact(string printed, string form)
        {
            var fragment = fragments.FirstOrDefault(item => item.Tokens.Any(token => token.Printed == printed && token.Form == form));
            return fragment is null ? null
                : new JsonObject { ["refs"] = Refs([fragment.Id]), ["token"] = fragment.Tokens.First(token => token.Printed == printed && token.Form == form).Id };
        }
        JsonObject? TextFact(string text)
        {
            var fragment = fragments.FirstOrDefault(item => Norm(item.Text) == Norm(text));
            return fragment is null ? null : new JsonObject { ["refs"] = Refs([fragment.Id]), ["token"] = null };
        }
        var currencyFragment = fragments.FirstOrDefault(item => item.Tokens.Any(token => token.Form == "currency"));
        var facts = new JsonObject
        {
            ["merchant"] = TextFact(truth.Merchant),
            ["legalName"] = null,
            ["vatNumber"] = TokenFact(truth.VatNumber, "integer"),
            ["address"] = TextFact(truth.Address),
            ["date"] = TokenFact(truth.Date, "date"),
            ["time"] = TokenFact(truth.Time, "time"),
            ["number"] = TokenFact(truth.Number, "serial"),
            ["currency"] = currencyFragment is null ? null
                : new JsonObject { ["refs"] = Refs([currencyFragment.Id]), ["token"] = currencyFragment.Tokens.First(token => token.Form == "currency").Id },
            ["total"] = total
        };
        var answer = new JsonObject { ["facts"] = facts, ["events"] = events };
        return (answer.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), decisions);
    }

    private static JsonArray Refs(IEnumerable<string> ids) => new(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());

    private static JsonObject Event(string kind, List<string> refs, string? amount, string? vat, string? method) => new()
    {
        ["kind"] = kind, ["refs"] = Refs(refs), ["amount"] = amount, ["quantity"] = null, ["unitPrice"] = null, ["vatRate"] = vat,
        ["method"] = method, ["parent"] = null
    };

    public static string Norm(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>The printed number appears in the text as a whole number (not inside a longer one).</summary>
    public static bool PrintedIn(string text, string printed)
        => Regex.IsMatch(text, @"(?<![0-9.,])" + Regex.Escape(printed) + @"(?![0-9.,])", RegexOptions.CultureInvariant);
}
