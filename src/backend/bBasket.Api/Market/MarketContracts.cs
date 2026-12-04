using System.Text.Json.Serialization;
using bBasket.Domain.Pricing;

namespace bBasket.Api.Market;

/// <summary>Basis of a price series (the normalized price denominator): kg for NetMass/DrainedMass, l for Volume, pz for Item, pack for Pack.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceSeriesBasis>))]
internal enum PriceSeriesBasis { NetMass, DrainedMass, Volume, Item, Pack }

/// <summary>Promotion kind of spec 06: Regular (no discount), GeneralPromotion, Personal (a personal discount) or Unknown (not attributable).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PricePromotion>))]
internal enum PricePromotion { Regular, GeneralPromotion, Personal, Unknown }

internal static class PriceContracts
{
    public static PriceSeriesBasis Series(PriceBasis basis) => Enum.Parse<PriceSeriesBasis>(basis.ToString());
    public static PricePromotion Promotion(PromotionKind kind) => Enum.Parse<PricePromotion>(kind.ToString());
}

/// <summary>
/// One shared market observation. Allowlist only: no source, actor, workspace, receipt, note or exact time (the day is the
/// printed local purchase day). Every observation counts once; the count is of observations, never of users or receipts.
/// Decimals are invariant strings; display rounding belongs to the client. <c>SeriesKey</c> (opaque, null when the price is
/// comparable with nothing, e.g. a pack price without format) and <c>SeriesBasis</c> follow the same series rule as the personal
/// price list: one trend line per key.
/// </summary>
internal sealed record MarketPriceView(
    DateOnly Date, Guid ProductId, string ProductName, Guid? FormatId, Guid? MerchandiseProductId, string? MerchandiseName,
    Guid StoreId, Guid ChainId, string ChainName, string? StoreCity, string? StoreAddress, string Currency, string SaleQuantity, string SaleUnit,
    string UnitSalePrice, string ComparableAmount, string NormalizedPrice, string Basis, string NormalizedUnit,
    PricePromotion Promotion, string Quality, string RuleVersion, string? FormatNetQuantity, string? FormatNetUnit,
    string? FormatDrainedQuantity, string? FormatDrainedUnit, int? FormatPackCount, string? FormatQuantityPerPiece, string? FormatPerPieceUnit,
    string? SeriesKey, PriceSeriesBasis SeriesBasis);

/// <summary><c>Reason</c> (null when comparable) is a stable enum: see <see cref="PriceNotComparable"/>.</summary>
internal sealed record MarketComparisonView(bool Comparable, PriceNotComparable? Reason);

/// <summary>A page of market prices: <c>ObservationCount</c> is the total of matching observations (not users).</summary>
internal sealed record MarketPricesView(MarketPriceView[] Items, int ObservationCount, MarketComparisonView Comparison, string? NextCursor);

/// <summary>
/// Owner-only status of a private price source (never reaches the market DTOs). Besides status and reason it carries what the owner needs
/// to act: the printed line description, the receipt day, which identity part is missing and the machine-readable
/// <c>SuggestedAction</c> (the first of <c>SuggestedActions</c>; see <see cref="PriceSourceAdvice"/>).
/// </summary>
internal sealed record PriceSourceView(Guid Id, Guid ReceiptId, Guid RevisionId, Guid LineIdentityId, string Status, string? Reason,
    string RuleVersion, long? AuthorizationVersion, bool Published, DateTimeOffset UpdatedAt,
    DateOnly? ReceiptDate, string? PrintedDescription, string? LineKind, Guid? ProductId, string? ProductName, Guid? StoreId,
    bool MissingProduct, bool MissingStore, string SuggestedAction, string[] SuggestedActions);

/// <summary>
/// A page of sources (newest receipt day first, then id) plus, on the first page only (no cursor), the counts of the workspace's live (not
/// Withdrawn) sources in the same receipt/line scope, ignoring status and reason filters. Later pages have a null summary.
/// </summary>
internal sealed record PriceSourcesView(PriceSourceView[] Items, string? NextCursor, PriceSourcesSummaryView? Summary);

/// <summary><c>SharingEnabled</c> is the current general Price opt-in; <c>Total</c> counts live sources; <c>ByReason</c> is where the pending ones are stuck and what to do.</summary>
internal sealed record PriceSourcesSummaryView(bool SharingEnabled, int Total, PriceSourceStatusCount[] ByStatus, PriceSourceReasonCount[] ByReason);
internal sealed record PriceSourceStatusCount(string Status, int Count);
internal sealed record PriceSourceReasonCount(string Status, string Reason, string SuggestedAction, int Count);

/// <summary>Optional receipt scope of an owner re-evaluation (at most 100; none means every live source of the workspace).</summary>
internal sealed record PriceSourcesReevaluateInput(Guid[]? ReceiptIds);

/// <summary>
/// <c>Evaluated</c> live sources were re-checked by the projection; <c>Changed</c> moved to another status, reason or observation;
/// <c>Summary</c> counts the live sources of the same scope (the listed receipts, or the workspace). Never changes the consent.
/// </summary>
internal sealed record PriceSourcesReevaluateView(int Evaluated, int Changed, PriceSourcesSummaryView Summary);
