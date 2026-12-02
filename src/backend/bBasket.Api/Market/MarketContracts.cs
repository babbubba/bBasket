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

/// <summary>
/// Owner-only status of a private price source (never reaches the market DTOs). Besides status and reason it carries what the owner needs
/// to act: the printed line description, the receipt day, which identity part is missing and the machine-readable
/// <c>SuggestedAction</c> (the first of <c>SuggestedActions</c>; see <see cref="PriceSourceAdvice"/>).
/// </summary>
internal sealed record PriceSourceView(Guid Id, Guid ReceiptId, Guid RevisionId, Guid LineIdentityId, string Status, string? Reason,
    string RuleVersion, long? AuthorizationVersion, bool Published, DateTimeOffset UpdatedAt,
    DateOnly? ReceiptDate, string? PrintedDescription, string? LineKind, Guid? ProductId, string? ProductName, Guid? StoreId,
    bool MissingProduct, bool MissingStore, string SuggestedAction, string[] SuggestedActions);

/// <summary>A page of sources plus the counts of the workspace's live (not Withdrawn) sources in the same receipt/line scope, ignoring status and reason filters.</summary>
internal sealed record PriceSourcesView(PriceSourceView[] Items, string? NextCursor, PriceSourcesSummaryView Summary);

/// <summary><c>SharingEnabled</c> is the current general Price opt-in; <c>Total</c> counts live sources; <c>ByReason</c> is where the pending ones are stuck and what to do.</summary>
internal sealed record PriceSourcesSummaryView(bool SharingEnabled, int Total, PriceSourceStatusCount[] ByStatus, PriceSourceReasonCount[] ByReason);
internal sealed record PriceSourceStatusCount(string Status, int Count);
internal sealed record PriceSourceReasonCount(string Status, string Reason, string SuggestedAction, int Count);

/// <summary>Optional receipt scope of an owner re-evaluation (at most 100; none means every live source of the workspace).</summary>
internal sealed record PriceSourcesReevaluateInput(Guid[]? ReceiptIds);

/// <summary><c>Evaluated</c> live sources were re-checked; <c>Changed</c> moved to another status, reason or observation. Never changes the consent.</summary>
internal sealed record PriceSourcesReevaluateView(int Evaluated, int Changed, PriceSourcesSummaryView Summary);
