namespace bBasket.Api.Market;

/// <summary>
/// One shared market observation. Allowlist only: no source, actor, workspace, receipt, note or exact time (the day is the
/// printed local purchase day). Every observation counts once; the count is of observations, never of users or receipts.
/// Decimals are invariant strings; display rounding belongs to the client.
/// </summary>
internal sealed record MarketPriceView(
    DateOnly Date, Guid ProductId, string ProductName, Guid? FormatId, Guid? MerchandiseProductId, string? MerchandiseName,
    Guid StoreId, Guid ChainId, string ChainName, string? StoreCity, string? StoreAddress, string Currency, string SaleQuantity, string SaleUnit,
    string UnitSalePrice, string ComparableAmount, string NormalizedPrice, string Basis, string NormalizedUnit,
    string Promotion, string Quality, string RuleVersion, string? FormatNetQuantity, string? FormatNetUnit,
    string? FormatDrainedQuantity, string? FormatDrainedUnit, int? FormatPackCount, string? FormatQuantityPerPiece, string? FormatPerPieceUnit);

internal sealed record MarketComparisonView(bool Comparable, string? Reason);

/// <summary>A page of market prices: <c>ObservationCount</c> is the total of matching observations (not users).</summary>
internal sealed record MarketPricesView(MarketPriceView[] Items, int ObservationCount, MarketComparisonView Comparison, string? NextCursor);

/// <summary>Owner-only status of a private price source (never reaches the market DTOs).</summary>
internal sealed record PriceSourceView(Guid Id, Guid ReceiptId, Guid RevisionId, Guid LineIdentityId, string Status, string? Reason,
    string RuleVersion, long? AuthorizationVersion, bool Published, DateTimeOffset UpdatedAt);

internal sealed record PriceSourcesView(PriceSourceView[] Items, string? NextCursor);
