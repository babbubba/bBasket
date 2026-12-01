using System.Security.Cryptography;
using System.Text;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Infrastructure.Resolution;

/// <summary>Stable codes of the resolution step. Review reasons are codes, never model text.</summary>
public static class ResolutionStatus
{
    /// <summary>Checkpoint written after the ProductResolver, before the job commits; never shown as a final state.</summary>
    public const string InProgress = "InProgress";
    public const string Complete = "Complete";
    /// <summary>Some lines stayed unresolved because of budget, timeout or a provider failure; they carry a review reason.</summary>
    public const string Partial = "Partial";
}

public static class ResolutionReasons
{
    public const string BudgetExhausted = "ResolutionBudgetExhausted";
    public const string Timeout = "ResolutionTimeout";
    public const string MissingPurchaseDate = "MissingPurchaseDate";
    public const string ResolverFailed = "ResolverFailed";
    public const string ClassifierFailed = "ClassifierFailed";
    public const string FormatUnresolved = "FormatUnresolved";
    public const string ResolutionUnavailable = "ResolutionUnavailable";
    public const string UnknownChain = "UnknownChain";
    public const string AmbiguousChain = "AmbiguousChain";
    public const string NoMerchantName = "NoMerchantName";
    public const string NoStoreMatch = "NoStoreMatch";
    public const string StoreConflict = "StoreConflict";
}

/// <summary>Where a suggestion comes from. Only the deterministic lookups ever become the line identity.</summary>
public static class ResolutionProvenance
{
    public const string None = "None";
    public const string VerifiedAlias = "VerifiedAlias";
    public const string AiProposal = "AiProposal";
    public const string Deterministic = "Deterministic";
}

/// <summary>
/// Outcome of the deterministic routing step of one receipt job, stored in the extraction review JSON (no table). Lines
/// whose <c>Provenance</c> is <c>VerifiedAlias</c> were applied to the draft; everything else is a suggestion for the owner.
/// <c>InputDraftVersion</c> is the draft version the job was bound to: a result for another version is never applied.
/// </summary>
public sealed record ReceiptResolutionReview(string Status, long InputDraftVersion, ReceiptStoreResolution Store,
    IReadOnlyList<ReceiptLineResolution> Lines, ReceiptResolutionCalls Calls, IReadOnlyList<string> Reasons);

/// <summary>
/// <c>Kind</c>: Matched (store assigned), Candidates (never assigned), Unresolved, Preserved (the draft already had a store).
/// A VAT number never identifies a store: only a verified store code inside the chain, or the unique exact address of that chain.
/// </summary>
public sealed record ReceiptStoreResolution(string Kind, Guid? ChainId, Guid? StoreId,
    IReadOnlyList<ReceiptStoreCandidate> Candidates, IReadOnlyList<string> Reasons);

public sealed record ReceiptStoreCandidate(Guid StoreId, string? StoreCode, string? Address, string? City, IReadOnlyList<string> Matches);

/// <summary>
/// Per economic line. <c>Kind</c> is the AliasResolver kind (Gtin, RetailerCode, PrivateOverride, VerifiedAlias, Candidates,
/// Ambiguous, Conflict, Unresolved). <c>TextHash</c> fingerprints the line text the result was computed for: an edit of the
/// line makes the entry stale (<c>Stale</c>, suggestions removed). <c>ResolverState</c>/<c>ClassifierState</c> are null when the
/// specialist was not needed; otherwise the decision, <c>Unknown:Code</c> when the resolver rejected the item itself (InvalidCandidate,
/// MissingDecision, DuplicateDecision, ProposalWithoutName, ...), <c>Failed:Code</c>, <c>BudgetExhausted</c>, <c>Timeout</c>.
/// </summary>
public sealed record ReceiptLineResolution(Guid LineIdentityId, string TextHash, string Kind, string Provenance,
    Guid? ProductId, Guid? FormatId, string? FormatSource, bool NeedsReview, IReadOnlyList<string> Reasons,
    IReadOnlyList<ReceiptProductSuggestion> Candidates, ReceiptProductSuggestion? Suggestion, ReceiptProductProposal? Proposal,
    ReceiptMerchandiseSuggestion? Merchandise, string? ResolverState = null, string? ClassifierState = null, bool Stale = false);

/// <summary>A product (and optional verified format) the owner may pick. <c>Source</c> is Identifier, PrivateOverride, Alias,
/// ProductName or ProductResolver; a ProductResolver suggestion has provenance AiProposal and is never applied.</summary>
public sealed record ReceiptProductSuggestion(Guid ProductId, Guid? FormatId, string Source, double? Score, string Provenance,
    string? Reason);

/// <summary>A new commercial product drafted by the ProductResolver; T24 turns it into a private catalog proposal.</summary>
public sealed record ReceiptProductProposal(string Name, string? BrandHint, string? FormatHint, string Provenance, string? Reason);

/// <summary>A merchandise family suggestion of the classifier for a known unclassified product or a new proposal.</summary>
public sealed record ReceiptMerchandiseSuggestion(string Decision, Guid? MerchandiseProductId, string? ProposedName,
    Guid? CategoryId, string Provenance, string? Reason);

/// <summary>
/// Per-job evidence of specialist use (counts only, no text). <c>*Calls</c> are provider calls charged to the job budget;
/// <c>Budget</c>/<c>Used</c> the job's fixed budget and calls used when the step finished.
/// </summary>
public sealed record ReceiptResolutionCalls(int MatchedLines, int KnownClassifiedSkipped, int ResolverLines, int ResolverCalls,
    int ClassifierItems, int ClassifierCalls, int Budget, int Used);

/// <summary>Text of a draft line as the resolution step and the review editor see it.</summary>
public static class ReceiptLineText
{
    /// <summary>Description shown to the owner: the manual description, else the printed fragments joined on one line.</summary>
    public static string? Display(ReceiptLineVersion line)
        => line.ManualDescription ?? (line.RawText is { } raw
            ? string.Join(' ', raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) : null);

    /// <summary>Fingerprint of the display text: changes as soon as the owner edits the description.</summary>
    public static string Hash(ReceiptLineVersion line)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Display(line) ?? ""))).Substring(0, 16);

    /// <summary>
    /// Product description used for alias lookup: the manual text, else the first printed fragment without the printed
    /// amounts of the line (the quantity and price fragments of a multi-line item are not part of the product name).
    /// </summary>
    public static string? Resolution(ReceiptLineVersion line)
    {
        if (line.ManualDescription is { Length: > 0 } manual) return manual;
        var first = line.RawText?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null) return null;
        var tokens = first.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var kept = new List<string>();
        var afterAmount = false;
        foreach (var token in tokens)
        {
            if (IsPrintedAmount(token, line))
            {
                afterAmount = true;
                continue;
            }
            // A VAT letter or rate printed right after the amount is not part of the name either.
            if (afterAmount && (token.Length == 1 && char.IsLetter(token[0]) || token.EndsWith('%'))) continue;
            afterAmount = false;
            kept.Add(token);
        }
        var text = string.Join(' ', kept);
        return text.Length > 0 ? text : first;
    }

    private static bool IsPrintedAmount(string token, ReceiptLineVersion line)
    {
        var text = token.Trim('-', '−', '€');
        if (text.Length == 0 || !text.Any(character => character is ',' or '.')) return false;
        if (!decimal.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var value)) return false;
        return line.PrintedAmount is { } amount && value == Math.Abs(amount) ||
               line.PrintedUnitPrice is { } price && value == Math.Abs(price);
    }
}
