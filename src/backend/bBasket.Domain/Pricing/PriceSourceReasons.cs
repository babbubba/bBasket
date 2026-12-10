namespace bBasket.Domain.Pricing;

/// <summary>
/// The reason codes a private price source can carry (persisted in <c>price_observation_sources.reason</c>, shown to the owner).
/// <see cref="PricePublicationPolicy"/> and the projection write only these; <see cref="PriceSourceAdvice"/> maps every one of them.
/// </summary>
public static class PriceSourceReasons
{
    public const string Evaluating = "Evaluating";
    /// <summary>Legacy pending state written by the T28 migration before the first re-evaluation.</summary>
    public const string MarketDerivationPending = "MarketDerivationPending";
    public const string ReceiptVoided = "ReceiptVoided";
    public const string ReceiptRevisionSuperseded = "ReceiptRevisionSuperseded";
    public const string ReceiptDiscrepancy = "ReceiptDiscrepancy";
    public const string NotAProductLine = "NotAProductLine";
    public const string VerifiedIdentityRequired = "VerifiedIdentityRequired";
    public const string IdentitySuspended = "IdentitySuspended";
    public const string CurrencyUnknown = "CurrencyUnknown";
    public const string QuantityUncertain = "QuantityUncertain";
    public const string SaleUnitUnknown = "SaleUnitUnknown";
    public const string PriceUnknown = "PriceUnknown";
    /// <summary>eligibility-v2 (ADR-36): the line amount's association with its printed row is Unverified or in Conflict.</summary>
    public const string AmountAssociationUnverified = "AmountAssociationUnverified";
    /// <summary>
    /// ADR-36 addendum of 2026-12-09: the deploy does not trust extracted amounts (<c>PricePublication:TrustExtractedAmounts</c> false),
    /// and the amount is neither entered nor attested by the owner (Verified or NotAssessed).
    /// </summary>
    public const string AutomaticPublicationSuspended = "AutomaticPublicationSuspended";
    /// <summary>
    /// ADR-36 addendum of 2026-12-09: the deploy does not trust extracted amounts and the line net depends on a line discount, which
    /// is always extracted (the owner can neither enter nor attest one). Lifted only by turning the option on.
    /// </summary>
    public const string DiscountPublicationSuspended = "DiscountPublicationSuspended";
    /// <summary>
    /// Re-review N1 of 2026-12-10: the deploy does not trust extracted amounts and the line net is not exactly the amount the line shows
    /// (another component, such as a rounding, is attached to the line, or the net differs). Lifted only by turning the option on.
    /// </summary>
    public const string AdjustmentPublicationSuspended = "AdjustmentPublicationSuspended";
    public const string PersonalDiscountNotSeparable = "PersonalDiscountNotSeparable";
    public const string AttributionUnknown = "AttributionUnknown";
    public const string FormatUnitUnknown = "FormatUnitUnknown";
    public const string PriceOutsidePrecision = "PriceOutsidePrecision";
    public const string NormalizationUnknown = "NormalizationUnknown";
    public const string PriceOptInRequired = "PriceOptInRequired";
    public const string Eligible = "Eligible";

    public static IReadOnlyList<string> All { get; } =
    [
        Evaluating, MarketDerivationPending, ReceiptVoided, ReceiptRevisionSuperseded, ReceiptDiscrepancy, NotAProductLine,
        VerifiedIdentityRequired, IdentitySuspended, CurrencyUnknown, QuantityUncertain, SaleUnitUnknown, PriceUnknown,
        AmountAssociationUnverified, AutomaticPublicationSuspended, DiscountPublicationSuspended, AdjustmentPublicationSuspended, PersonalDiscountNotSeparable, AttributionUnknown, FormatUnitUnknown, PriceOutsidePrecision,
        NormalizationUnknown, PriceOptInRequired, Eligible
    ];
}

/// <summary>The current facts of one source that can make its stored reason stale (the source is re-evaluated only on triggers).</summary>
/// <param name="MissingProduct">The line has no catalog product.</param>
/// <param name="MissingStore">The revision has no store.</param>
/// <param name="IdentityVerified">Product, store (with its chain) and the line's format, when any, are all Verified now.</param>
/// <param name="SharingEnabled">The workspace's general Price opt-in is active now.</param>
public sealed record PriceSourceAdviceFacts(bool MissingProduct, bool MissingStore, bool IdentityVerified, bool SharingEnabled);

/// <summary>
/// Machine-readable corrective actions of a price source: the reason says why it was not published when last evaluated, the
/// current facts say whether that is still true. When the blocking fact has since been fixed (identity now verified, consent now
/// active) the action is <see cref="Reevaluate"/>. The first action is the primary one; the server never performs it.
/// </summary>
public static class PriceSourceAdvice
{
    public const string ProposeOrLinkProduct = "ProposeOrLinkProduct";
    public const string AssociateStore = "AssociateStore";
    public const string CorrectQuantity = "CorrectQuantity";
    public const string CorrectPrice = "CorrectPrice";
    public const string EnableSharing = "EnableSharing";
    public const string ReviewReceipt = "ReviewReceipt";
    public const string WaitForCuratorReview = "WaitForCuratorReview";
    public const string Reevaluate = "Reevaluate";
    public const string None = "None";

    public static IReadOnlyList<string> Actions { get; } =
        [ProposeOrLinkProduct, AssociateStore, CorrectQuantity, CorrectPrice, EnableSharing, ReviewReceipt, WaitForCuratorReview, Reevaluate, None];

    private static readonly string[] NoAction = [None];

    /// <summary>One rule per reason of <see cref="PriceSourceReasons.All"/> (a test keeps both lists equal).</summary>
    public static IReadOnlyDictionary<string, Func<PriceSourceAdviceFacts, string[]>> Rules { get; } =
        new Dictionary<string, Func<PriceSourceAdviceFacts, string[]>>(StringComparer.Ordinal)
        {
            [PriceSourceReasons.Evaluating] = _ => [Reevaluate],
            [PriceSourceReasons.MarketDerivationPending] = _ => [Reevaluate],
            [PriceSourceReasons.ReceiptVoided] = _ => NoAction,
            [PriceSourceReasons.ReceiptRevisionSuperseded] = _ => NoAction,
            [PriceSourceReasons.ReceiptDiscrepancy] = _ => [ReviewReceipt],
            [PriceSourceReasons.NotAProductLine] = _ => NoAction,
            [PriceSourceReasons.VerifiedIdentityRequired] = facts => (facts.MissingProduct, facts.MissingStore) switch
            {
                (true, true) => [ProposeOrLinkProduct, AssociateStore],
                (true, false) => [ProposeOrLinkProduct],
                (false, true) => [AssociateStore],
                _ => facts.IdentityVerified ? [Reevaluate] : [WaitForCuratorReview]
            },
            [PriceSourceReasons.IdentitySuspended] = facts => facts.IdentityVerified ? [Reevaluate] : [WaitForCuratorReview],
            [PriceSourceReasons.CurrencyUnknown] = _ => [ReviewReceipt],
            [PriceSourceReasons.QuantityUncertain] = _ => [CorrectQuantity],
            [PriceSourceReasons.SaleUnitUnknown] = _ => [CorrectQuantity],
            [PriceSourceReasons.PriceUnknown] = _ => [CorrectPrice],
            // The owner opens the receipt and edits or confirms the line amount (attestation); retyping the same value is not enough.
            [PriceSourceReasons.AmountAssociationUnverified] = _ => [ReviewReceipt],
            // The owner revises the receipt and attests (or corrects) the amount of the line, one line at a time.
            [PriceSourceReasons.AutomaticPublicationSuspended] = _ => [ReviewReceipt],
            // Nothing the owner can do: the discount is extracted and stays out of the shared prices while the suspension lasts.
            [PriceSourceReasons.DiscountPublicationSuspended] = _ => NoAction,
            [PriceSourceReasons.AdjustmentPublicationSuspended] = _ => NoAction,
            [PriceSourceReasons.PersonalDiscountNotSeparable] = _ => NoAction,
            [PriceSourceReasons.AttributionUnknown] = _ => [ReviewReceipt],
            [PriceSourceReasons.FormatUnitUnknown] = _ => [WaitForCuratorReview],
            [PriceSourceReasons.PriceOutsidePrecision] = _ => [ReviewReceipt],
            [PriceSourceReasons.NormalizationUnknown] = _ => [ReviewReceipt],
            [PriceSourceReasons.PriceOptInRequired] = facts => facts.SharingEnabled ? [Reevaluate] : [EnableSharing],
            [PriceSourceReasons.Eligible] = _ => NoAction
        };

    /// <summary>The actions for a reason given the current facts; an unknown (or missing) reason has none.</summary>
    public static string[] For(string? reason, PriceSourceAdviceFacts facts)
        => reason is not null && Rules.TryGetValue(reason, out var rule) ? rule(facts) : NoAction;
}
