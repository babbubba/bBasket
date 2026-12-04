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
    /// <summary>Several verified stores of the chain share the printed address: the owner picks one.</summary>
    public const string StoreAddressAmbiguous = "StoreAddressAmbiguous";
    /// <summary>The printed store code is not a verified code of the recognized chain (the address then only suggests).</summary>
    public const string StoreCodeUnknown = "StoreCodeUnknown";
    /// <summary>Only suggestions exist (address variants, partial evidence); none was assigned.</summary>
    public const string StoreCandidatesOnly = "StoreCandidatesOnly";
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

/// <summary>
/// A possible store, never assigned. <c>Matches</c> lists how it was found (StoreCode, Address: exact verified keys;
/// AddressSimilar: trigram suggestion, with <c>Similarity</c>). <c>Evidence</c> qualifies it against the printed facts.
/// </summary>
public sealed record ReceiptStoreCandidate(Guid StoreId, string? StoreCode, string? Address, string? City, IReadOnlyList<string> Matches,
    string? PostalCode = null, Guid? ChainId = null, double? Similarity = null, StoreEvidence? Evidence = null);

/// <summary>
/// What a candidate has in common with the printed receipt: each flag is true (same), false (different) or null (not comparable,
/// one side is missing). <c>City</c> is only ever true or null; <c>Vat</c> compares the legal entity's VAT, never selects a store.
/// Every candidate belongs to the recognized chain (<see cref="ReceiptStoreResolution.ChainId"/>). Reviews stored before X4-B1-fix
/// may still carry a <c>sameChain</c> field: it is ignored when read.
/// </summary>
public sealed record StoreEvidence(bool? PostalCode, bool? City, bool? Civic, bool? StoreCode, bool? Vat);

/// <summary>
/// Per economic line. <c>Kind</c> is the AliasResolver kind (Gtin, RetailerCode, PrivateOverride, VerifiedAlias, Candidates,
/// Ambiguous, Conflict, Unresolved). <c>TextHash</c> is the legacy fingerprint of the displayed line text; <c>IdentityHash</c>
/// (line-id-v1, X3) fingerprints the line identity (cleaned description and printed code, never prices, VAT or quantities):
/// a change of the identity makes the entry stale (<c>Stale</c>, suggestions removed), a correction of an amount or of the
/// description's economic tail does not. Entries without <c>IdentityHash</c> are legacy and are read through
/// <see cref="ReceiptLineText.Matches"/>. <c>ResolverState</c>/<c>ClassifierState</c> are null when the
/// specialist was not needed; otherwise the decision, <c>Unknown:Code</c> when the resolver rejected the item itself (InvalidCandidate,
/// MissingDecision, DuplicateDecision, ProposalWithoutName, ...), <c>Failed:Code</c>, <c>BudgetExhausted</c>, <c>Timeout</c>.
/// </summary>
public sealed record ReceiptLineResolution(Guid LineIdentityId, string TextHash, string Kind, string Provenance,
    Guid? ProductId, Guid? FormatId, string? FormatSource, bool NeedsReview, IReadOnlyList<string> Reasons,
    IReadOnlyList<ReceiptProductSuggestion> Candidates, ReceiptProductSuggestion? Suggestion, ReceiptProductProposal? Proposal,
    ReceiptMerchandiseSuggestion? Merchandise, string? ResolverState = null, string? ClassifierState = null, bool Stale = false,
    string? IdentityHash = null);

/// <summary>A product (and optional verified format) the owner may pick. <c>Source</c> is Identifier, PrivateOverride, Alias,
/// ProductName or ProductResolver; a ProductResolver suggestion has provenance AiProposal and is never applied.</summary>
public sealed record ReceiptProductSuggestion(Guid ProductId, Guid? FormatId, string Source, double? Score, string Provenance,
    string? Reason);

/// <summary>A new commercial product drafted by the ProductResolver; T24 turns it into a private catalog proposal.</summary>
public sealed record ReceiptProductProposal(string Name, string? BrandHint, string? FormatHint, string Provenance, string? Reason,
    string? VariantHint = null);

/// <summary>A merchandise family suggestion of the classifier for a known unclassified product or a new proposal.</summary>
public sealed record ReceiptMerchandiseSuggestion(string Decision, Guid? MerchandiseProductId, string? ProposedName,
    Guid? CategoryId, string Provenance, string? Reason);

/// <summary>
/// Per-job evidence of specialist use (counts only, no text). <c>*Calls</c> are provider calls charged to the job budget;
/// <c>Budget</c>/<c>Used</c> the job's fixed budget and calls used when the step finished.
/// </summary>
public sealed record ReceiptResolutionCalls(int MatchedLines, int KnownClassifiedSkipped, int ResolverLines, int ResolverCalls,
    int ClassifierItems, int ClassifierCalls, int Budget, int Used);
