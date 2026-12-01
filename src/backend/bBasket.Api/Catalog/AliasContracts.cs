using System.Text.Json.Serialization;

namespace bBasket.Api.Catalog;

/// <summary>
/// A curated global alias. <c>RawExample</c> is a short sanitized example of the printed text (never receipt context);
/// the normalized text is computed server-side with the current normalizer version.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AliasInput(Guid ChainId, Guid? StoreId, string? PrintedCode, string? RawExample, Guid ProductId,
    Guid? FormatId, DateOnly? ValidFrom, DateOnly? ValidTo, string? Status);

internal sealed record AliasView(Guid Id, Guid ChainId, Guid? StoreId, string? PrintedCode, string? RawExample,
    string NormalizedText, string NormalizerVersion, Guid ProductId, Guid? FormatId, string Status, DateOnly ValidFrom,
    DateOnly? ValidTo, long Version);

/// <summary>A private correction of the caller's workspace. Only the normalized text is stored, never the raw line.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AliasOverrideInput(Guid ChainId, Guid? StoreId, string? PrintedCode, string? RawText, Guid ProductId,
    Guid? FormatId, DateOnly? ValidFrom, DateOnly? ValidTo);

internal sealed record AliasOverrideView(Guid Id, Guid ChainId, Guid? StoreId, string? PrintedCode, string NormalizedText,
    string NormalizerVersion, Guid? ProductId, Guid? FormatId, string Status, DateOnly ValidFrom, DateOnly? ValidTo);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AliasResolveLine(Guid? ChainId, Guid? StoreId, DateOnly? LocalDate, string? RawText, string? PrintedCode,
    string? Gtin);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AliasResolveInput(AliasResolveLine[]? Lines);

internal sealed record AliasCandidateView(Guid ProductId, Guid? FormatId, double Score, string Source);

/// <summary>
/// Read-only preview of the deterministic resolution of one line. <c>Kind</c> is Gtin, RetailerCode, PrivateOverride or
/// VerifiedAlias for a match; Candidates or Unresolved when a resolver is needed; Ambiguous or Conflict when review is
/// needed. Candidates are proposals, never a match.
/// </summary>
internal sealed record AliasResolutionView(int Index, string Kind, Guid? ProductId, Guid? FormatId, string? FormatSource,
    bool IsClassified, bool NeedsResolver, bool NeedsClassifier, bool NeedsReview, string[] Reasons,
    AliasCandidateView[] Candidates, string NormalizerVersion, string NormalizedText, Guid? EvidenceId);

internal sealed record AliasResolveView(AliasResolutionView[] Lines);
