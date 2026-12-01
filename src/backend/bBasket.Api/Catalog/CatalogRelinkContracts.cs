using System.Text.Json.Serialization;
using bBasket.Domain.Catalog;

namespace bBasket.Api.Catalog;

/// <summary>Links (or unlinks, with a null proposal) a draft line to a proposal of the same workspace.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record LineLinkInput(Guid? ReceiptId, Guid? DraftId, Guid? LineIdentityId, Guid? ProposalId, long? ExpectedDraftVersion);

internal sealed record LineLinkView(Guid ReceiptId, Guid DraftId, long DraftVersion, Guid LineIdentityId, Guid? ProposalId,
    Guid? ProductId, Guid? FormatId, Guid[]? EquivalentLineIdentityIds = null);

/// <summary>What a resolver stage proposed for an unknown line (mirrors the product proposal draft: name, brand and format hints).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductSuggestionInput(string? Name, string? BrandHint, string? FormatHint, string? Variant,
    Guid? MerchandiseProductId, Guid? BrandId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FromLineInput(Guid? ReceiptId, Guid? DraftId, Guid? LineIdentityId, long? ExpectedDraftVersion,
    ProductSuggestionInput? Suggestion, bool? IncludeEquivalent = null);

internal sealed record FromLineView(ProposalBundleView Bundle, LineLinkView Link);

internal sealed record RelinkTargetView(Guid ProposalId, string Key, Guid ProductId, Guid? FormatId);

/// <summary>
/// One line of the owner's published Active revisions. <c>Match</c> is Linked (the line points at the proposal) or AliasMatch
/// (exact approved alias scope, text and date). Only <c>Ready</c> lines are selectable; AlreadyLinked needs nothing and
/// Pending lines (ambiguous target, line resolved to another product, unknown chain, open working draft...) are listed with a reason.
/// </summary>
internal sealed record RelinkLineView(Guid ReceiptId, Guid RevisionId, int RevisionNumber, DateOnly PurchaseDate, Guid LineIdentityId,
    int Sequence, string? Description, Guid? CurrentProductId, Guid? CurrentFormatId, Guid TargetProductId, Guid? TargetFormatId,
    string Match, string State, string? PendingReason, bool Selectable);

internal sealed record RelinkPreviewView(Guid BundleId, RelinkTargetView[] Targets, RelinkLineView[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RelinkSelectionInput(Guid? ReceiptId, Guid? LineIdentityId, Guid? ExpectedRevisionId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RelinkInput(RelinkSelectionInput[]? Selections);

internal sealed record RelinkReceiptResult(Guid ReceiptId, Guid RevisionId, int RevisionNumber, Guid[] RelinkedLineIdentityIds, bool NoOp);

internal sealed record RelinkResultView(Guid BundleId, RelinkReceiptResult[] Receipts);

/// <summary>An approved product proposal with the canonical records it produced (all global ids, resolved under the owner's workspace).</summary>
internal sealed record RelinkTarget(Guid ProposalId, Guid BundleId, string Key, Guid ProductId, bool ProductVerified, Guid? FormatId,
    DateOnly? FormatFrom, DateOnly? FormatTo, bool FormatVerified, PackShape? Pack, string? FormatNetUnit, decimal? FormatNetQuantity,
    IReadOnlyList<bBasket.Infrastructure.Persistence.GlobalReceiptAlias> Aliases);
