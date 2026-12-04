using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Api.Catalog;

/// <summary>Current authorization of one contribution type for the caller's workspace (default: not authorized, version 0).</summary>
internal sealed record ContributionView(string Type, bool IsAuthorized, long Version, DateTimeOffset? DecidedAt, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ContributionDecisionInput(bool? Authorized, string? Reason, long? ExpectedVersion);

/// <summary>Private status of one approved proposal's link to the global record (no global raw evidence).</summary>
internal sealed record ContributionSourceView(Guid ProposalId, Guid BundleId, string CanonicalType, Guid CanonicalId,
    long CanonicalVersion, string Status, bool Reused, long AuthorizationVersion);

/// <summary>
/// Private pointer to what a proposal was derived from (a receipt line identity or a receipt of the same workspace).
/// It is stored only in the private proposal and source, never in a reviewer projection.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProposalEvidenceInput(string? Kind, Guid? Id);

/// <summary>
/// One typed proposal item. <c>Type</c> is Brand, MerchandiseProduct, CommercialProduct, ProductFormat, ProductIdentifier,
/// GlobalReceiptAlias or, for retailers (X4), RetailChain (Name, Country, Aliases), RetailerLegalEntity (Name = legal name, Country,
/// VatNumber) or Store (ChainKey or ChainId, LegalEntityKey or LegalEntityId, StoreCode, Address, City, PostalCode, Country, TimeZone);
/// only the fields of that type are accepted. Dependencies point at other items of the bundle by
/// local key (<c>BrandKey</c>, <c>ProductKey</c>...) or at an existing Verified global record by id.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProposalItemInput(string? Key, string? Type, string? Name = null, string? Country = null, string[]? Aliases = null, string[]? Synonyms = null, string? PreferredComparisonBasis = null, Guid? CategoryId = null, string? Variant = null, string? BrandKey = null, Guid? BrandId = null, string? MerchandiseKey = null, Guid? MerchandiseProductId = null, string? ProductKey = null, Guid? ProductId = null, string? FormatKey = null, Guid? FormatId = null, decimal? NetQuantity = null, string? NetUnit = null, decimal? DrainedQuantity = null, string? DrainedUnit = null, int? PackCount = null, decimal? QuantityPerPiece = null, string? SaleUnit = null, DateOnly? ValidFrom = null, DateOnly? ValidTo = null, Guid? SupersedesFormatId = null, string? Gtin = null, Guid? ChainId = null, Guid? StoreId = null, string? PrintedCode = null, string? RawExample = null, Guid? TargetCanonicalId = null, long? ExpectedGlobalVersion = null, ProposalEvidenceInput? Evidence = null, string? ChainKey = null, string? LegalEntityKey = null, Guid? LegalEntityId = null, string? VatNumber = null, string? StoreCode = null, string? Address = null, string? City = null, string? PostalCode = null, string? TimeZone = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProposalBundleInput(ProposalItemInput[]? Items);

/// <summary>
/// Private view of one proposal for its workspace (includes the private evidence pointer). EvidenceReceiptId is the receipt
/// of a ReceiptLine evidence, filled on the owner's reads so the proposal can link back to its receipt.
/// </summary>
internal sealed record ProposalItemView(Guid Id, string Key, string Type, string Status, string[] DependsOn, JsonElement Payload,
    Guid? TargetCanonicalId, long? ExpectedGlobalVersion, Guid? ApprovedCanonicalId, long? ApprovedCanonicalVersion,
    bool ApprovedAsReuse, string? EvidenceKind, Guid? EvidenceId, string? Reason, Guid? EvidenceReceiptId = null);

internal sealed record ProposalBundleView(Guid Id, string Status, long Version, DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt, DateTimeOffset? DecidedAt, string? DecisionReason, ProposalItemView[] Items);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BundleTransitionInput(long? ExpectedVersion);

// ---- Curator review (sanitized) -------------------------------------------------------------------------------

/// <summary>Queue entry: no workspace, actor, evidence, source link or exact time.</summary>
internal sealed record ReviewBundleSummary(Guid Id, long Version, DateOnly SubmittedOn, int ItemCount, string[] Types);

/// <summary>One item as the curator sees it: commercial description and allowlisted fields only.</summary>
internal sealed record ReviewItemView(string Key, string Type, string Description, string[] DependsOn, JsonElement Fields,
    Guid? TargetCanonicalId, long? ExpectedGlobalVersion);

internal sealed record ReviewBundleView(Guid Id, long Version, DateOnly SubmittedOn, ReviewItemView[] Items);

/// <summary>Maps an item to an existing canonical record instead of creating one (the curator's choice).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReviewMappingInput(string? Key, Guid? ReuseCanonicalId, long? ExpectedGlobalVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BundleApproveInput(long? ExpectedVersion, ReviewMappingInput[]? Mappings);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BundleDecisionInput(long? ExpectedVersion, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ContextualApproveInput(ProposalItemInput[]? Items, ReviewMappingInput[]? Mappings);

internal sealed record ApprovedMappingView(string Key, string Type, Guid CanonicalId, long CanonicalVersion, bool Reused);

internal sealed record BundleApprovalView(Guid BundleId, string Status, long Version, ApprovedMappingView[] Mappings);

internal sealed record BundleDecisionView(Guid BundleId, string Status, long Version);

/// <summary>
/// A global record parked for curator review. <c>RecordLabel</c> names the record whatever its state (product: name, variant and
/// brand; brand: name; chain and legal entity: name and country; store: chain, address, postal code and city, code), read on the
/// server because the public reads return verified records only; null for the other record types or a record that no longer exists.
/// Global catalog data only, curator-only endpoint.
/// </summary>
internal sealed record CatalogReviewItemView(Guid Id, string EntityType, Guid EntityId, string Reason, string Status,
    string? CurrentRecordStatus, DateOnly CreatedOn, string? RecordLabel);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReviewResolveInput(string? Resolution);
