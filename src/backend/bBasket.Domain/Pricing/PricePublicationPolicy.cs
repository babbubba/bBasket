namespace bBasket.Domain.Pricing;

public enum PriceSourceOutcome { Published, PendingIdentity, PendingAuthorization, PendingReview, Ineligible, Withdrawn }

public enum DiscountOrigin { Unknown, General, Personal }

/// <summary>
/// How far the amount of a receipt line is known to belong to that line (ADR-36). NotAssessed: no check ran (history saved
/// before EV, or an extraction path that does not assess). Verified, Unverified, Conflict: the spatial check of the extraction.
/// Manual: the owner entered or changed the amount. Attested: the owner explicitly confirmed the printed amount of an
/// Unverified or Conflict line without changing it. Persisted by name: never rename.
/// </summary>
public enum LineAmountAssociation { NotAssessed, Verified, Unverified, Conflict, Manual, Attested }

public enum AmountAttestationOutcome { Attested, AlreadyEligible, NotRequired, AmountRequired }

/// <summary>Owner transitions of <see cref="LineAmountAssociation"/> (ADR-36, decision D2). Pure: same input, same result.</summary>
public static class LineAmountAssociations
{
    /// <summary>
    /// Association of a line after an owner save. A new owner line with an amount is Manual. For an existing line only a real
    /// change of the amount it shows makes it Manual: saving it again with the same amount (editors send every line on each
    /// save) never lifts an Unverified or Conflict line. Clearing the amount withdraws the owner's word: the line falls back to its
    /// extracted <paramref name="printedAmount"/>, which nobody entered nor confirmed, so a Manual or Attested line becomes
    /// Unverified (NotAssessed when nothing was printed either); any other association already describes the printed amount and
    /// is kept.
    /// </summary>
    public static LineAmountAssociation AfterOwnerSave(LineAmountAssociation? prior, decimal? shownAmount, decimal? savedAmount,
        decimal? printedAmount)
    {
        if (prior is not { } previous) return savedAmount.HasValue ? OwnerEnteredAmount() : LineAmountAssociation.NotAssessed;
        if (OwnerChangedAmount(shownAmount, savedAmount)) return OwnerEnteredAmount();
        if (!savedAmount.HasValue && PricePublicationPolicy.OwnerVouched(previous))
            return printedAmount.HasValue ? LineAmountAssociation.Unverified : LineAmountAssociation.NotAssessed;
        return previous;
    }

    /// <summary>
    /// The association a stored line really has. Manual means the owner typed the amount the line shows, so a Manual line that shows
    /// its extracted amount (no owner amount, a printed one) is read as Unverified: the state an owner save left behind before the
    /// clearing rule of <see cref="AfterOwnerSave"/> existed. Every reader of the association (price projection, attestation, line
    /// view, anomaly review, owner save) goes through this, so such rows stay private until the owner types or attests the amount.
    /// </summary>
    public static LineAmountAssociation Effective(LineAmountAssociation stored, decimal? manualAmount, decimal? printedAmount)
        => stored == LineAmountAssociation.Manual && !manualAmount.HasValue && printedAmount.HasValue ? LineAmountAssociation.Unverified : stored;

    /// <summary>True only when the owner really changed the amount a line shows (a new amount over a different shown one).</summary>
    public static bool OwnerChangedAmount(decimal? shownAmount, decimal? savedAmount) => savedAmount.HasValue && savedAmount != shownAmount;

    /// <summary>The one transition to Manual: the owner typed or changed the amount of the line.</summary>
    public static LineAmountAssociation OwnerEnteredAmount() => LineAmountAssociation.Manual;

    /// <summary>The one transition to Attested: the owner confirmed the amount the line shows, without changing it.</summary>
    public static LineAmountAssociation OwnerAttestedAmount() => LineAmountAssociation.Attested;

    /// <summary>
    /// Explicit owner attestation of the amount a line shows. Unverified and Conflict lines always need it; Verified and NotAssessed
    /// lines need it only while the automatic publication of extracted amounts is suspended (<paramref name="extractedAmountsTrusted"/>
    /// false, ADR-36 addendum of 2026-12-09); in both cases only when they show an amount. Manual and Attested lines are already
    /// eligible (idempotent no-op). Any value this rule does not know is never attestable (fail closed).
    /// </summary>
    public static AmountAttestationOutcome Attest(LineAmountAssociation current, decimal? shownAmount, bool extractedAmountsTrusted)
        => current switch
        {
            LineAmountAssociation.Manual or LineAmountAssociation.Attested => AmountAttestationOutcome.AlreadyEligible,
            LineAmountAssociation.Unverified or LineAmountAssociation.Conflict => Shown(shownAmount),
            LineAmountAssociation.Verified or LineAmountAssociation.NotAssessed when !extractedAmountsTrusted => Shown(shownAmount),
            _ => AmountAttestationOutcome.NotRequired
        };

    private static AmountAttestationOutcome Shown(decimal? shownAmount)
        => shownAmount.HasValue ? AmountAttestationOutcome.Attested : AmountAttestationOutcome.AmountRequired;
}

/// <summary>A counted discount component attached to the line. Inclusion/amount unknown means the line net is not reliable.</summary>
public sealed record LineDiscountFact(decimal? SignedAmount, DiscountOrigin Origin, bool InclusionKnown = true);

/// <summary>Catalog format (immutable pack description) as stored; units are the catalog strings.</summary>
public sealed record FormatFact(decimal? NetQuantity, string? NetUnit, decimal? DrainedQuantity, string? DrainedUnit,
    int? PackCount, decimal? QuantityPerPiece);

/// <summary>
/// Everything the deterministic publication policy looks at. The caller loads it from one consistent state (locks held),
/// the policy itself is pure: same facts, same decision.
/// </summary>
public sealed record PriceSourceFacts
{
    public required bool ReceiptActive { get; init; }
    public required bool RevisionCurrent { get; init; }
    public required bool Reconciled { get; init; }
    public required PriceLineKind LineKind { get; init; }
    public Guid? ProductId { get; init; }
    public bool ProductVerified { get; init; }
    public Guid? StoreId { get; init; }
    public bool StoreVerified { get; init; }
    public Guid? FormatId { get; init; }
    public bool FormatVerified { get; init; }
    public FormatFact? Format { get; init; }
    public string? Currency { get; init; }
    public decimal? Quantity { get; init; }
    public bool QuantityKnown { get; init; }
    public string? SaleUnit { get; init; }
    public decimal? PrintedUnitPrice { get; init; }
    public decimal? NetAmount { get; init; }
    public IReadOnlyList<LineDiscountFact> LineDiscounts { get; init; } = [];
    /// <summary>
    /// The amount the line shows (the owner's amount, or the printed one): the amount an attestation or an owner entry vouches for.
    /// While extracted amounts are not trusted, a net that differs from it (or a missing one) keeps the price private.
    /// </summary>
    public decimal? ShownAmount { get; init; }
    /// <summary>A component of the line other than its Base and its discounts (a rounding, for instance) is attached to it.</summary>
    public bool OtherLineComponents { get; init; }
    /// <summary>A counted document-level discount whose attribution is unknown: the line prices may or may not include it.</summary>
    public bool UnattributedDocumentDiscount { get; init; }
    public bool Authorized { get; init; }
    /// <summary>Association of the line amount with its printed row; history keeps NotAssessed and its previous eligibility.</summary>
    public LineAmountAssociation AmountAssociation { get; init; } = LineAmountAssociation.NotAssessed;
    /// <summary>
    /// Deploy option <c>PricePublication:TrustExtractedAmounts</c> (ADR-36 addendum of 2026-12-09). False (the default, also for a
    /// caller that forgets it): only amounts the owner entered or attested (Manual, Attested) can be published; Verified and NotAssessed
    /// stay PendingReview with <see cref="PriceSourceReasons.AutomaticPublicationSuspended"/>, and a line with a line discount stays
    /// PendingReview with <see cref="PriceSourceReasons.DiscountPublicationSuspended"/>; any other line component, or a net that is not
    /// the shown amount, gives <see cref="PriceSourceReasons.AdjustmentPublicationSuspended"/>. True: exactly eligibility-v2.
    /// </summary>
    public bool ExtractedAmountsTrusted { get; init; }
}

public sealed record PriceSourceDecision(PriceSourceOutcome Outcome, string Reason, PriceNormalization? Price = null,
    bool PersonalDiscountSeparated = false)
{
    public bool IsPublished => Outcome == PriceSourceOutcome.Published;
}

public enum PriceQuality { Normalized, PackPrice }

/// <summary>
/// Deterministic, versioned eligibility of one receipt line to become a shared market price (spec 03 lifecycle point 4,
/// spec 06). Order: receipt state, identity, derivation, authorization. Pending states say what is missing; nothing is
/// guessed: an unknown attribution or an unseparable personal discount never yields a market value.
/// eligibility-v2 (ADR-36, decisions D2/D4): an amount whose association with its printed row is Unverified or in Conflict stays
/// private (PendingReview) until the owner edits or attests it; Verified, Manual, Attested and NotAssessed (history) follow the
/// eligibility-v1 rules unchanged. ADR-36 addendum of 2026-12-09 (temporary, until R1, R2 and R3 are closed): unless the deploy
/// trusts extracted amounts (<see cref="PriceSourceFacts.ExtractedAmountsTrusted"/>), Verified and NotAssessed amounts stay private
/// too (AutomaticPublicationSuspended) until the owner attests or edits them, and so does every line with a line discount
/// (DiscountPublicationSuspended: the discount is extracted and cannot be attested). The rule version does not change: the reason tells
/// the mode, and with the option on every decision is exactly the eligibility-v2 one.
/// </summary>
public static class PricePublicationPolicy
{
    public const string PolicyVersion = "eligibility-v2";
    /// <summary>Stored as the source/observation rule version: normalization rule plus eligibility policy.</summary>
    public const string RuleVersion = PriceNormalizer.RuleVersion + "+" + PolicyVersion;
    public const decimal MarketNumericExclusiveLimit = 100_000_000_000_000m;
    public const int NormalizedPriceScale = 10;

    public static PriceSourceDecision Decide(PriceSourceFacts facts)
    {
        if (!facts.ReceiptActive) return new(PriceSourceOutcome.Withdrawn, PriceSourceReasons.ReceiptVoided);
        if (!facts.RevisionCurrent) return new(PriceSourceOutcome.Withdrawn, PriceSourceReasons.ReceiptRevisionSuperseded);
        if (!facts.Reconciled) return new(PriceSourceOutcome.Ineligible, PriceSourceReasons.ReceiptDiscrepancy);
        if (facts.LineKind != PriceLineKind.Product) return new(PriceSourceOutcome.Ineligible, PriceSourceReasons.NotAProductLine);

        if (facts.ProductId is null || facts.StoreId is null)
            return new(PriceSourceOutcome.PendingIdentity, PriceSourceReasons.VerifiedIdentityRequired);
        if (!facts.ProductVerified) return new(PriceSourceOutcome.PendingIdentity, PriceSourceReasons.IdentitySuspended);
        if (!facts.StoreVerified) return new(PriceSourceOutcome.PendingIdentity, PriceSourceReasons.IdentitySuspended);
        if (facts.FormatId is not null && !facts.FormatVerified) return new(PriceSourceOutcome.PendingIdentity, PriceSourceReasons.IdentitySuspended);

        // ADR-36 addendum (2026-12-09, F2): a line discount is an extracted amount nobody can enter or attest; while extracted amounts
        // are not trusted, a line whose net depends on one stays private, whatever the owner said about the line amount.
        if (!facts.ExtractedAmountsTrusted && facts.LineDiscounts.Count > 0)
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.DiscountPublicationSuspended);
        // Re-review N1 (2026-12-10): the shared price must be exactly the amount the owner entered or confirmed. Any other component
        // attached to the line (a rounding the extraction tied to it) or a net that is not the shown amount keeps it private.
        if (!facts.ExtractedAmountsTrusted && (facts.OtherLineComponents || facts.NetAmount != facts.ShownAmount))
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.AdjustmentPublicationSuspended);
        if (!AmountTrusted(facts.AmountAssociation)) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.AmountAssociationUnverified);
        if (!facts.ExtractedAmountsTrusted && !OwnerVouched(facts.AmountAssociation))
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended);
        if (facts.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetter))
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.CurrencyUnknown);
        if (!facts.QuantityKnown || facts.Quantity is not > 0m) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.QuantityUncertain);
        if (!PriceUnitParser.TryParse(facts.SaleUnit, out var saleUnit)) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.SaleUnitUnknown);
        if (facts.NetAmount is not > 0m) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.PriceUnknown);

        var attribution = Attribute(facts, out var attributionReason);
        if (attributionReason is not null)
            return new(attribution.Kind == PromotionKind.Personal ? PriceSourceOutcome.Ineligible : PriceSourceOutcome.PendingReview,
                attributionReason);

        PriceFormatSnapshot? format = null;
        if (facts.FormatId is not null)
        {
            if (!TryFormat(facts.Format, out format)) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.FormatUnitUnknown);
        }
        var line = new PriceLineInput(PriceLineKind.Product, facts.Quantity, saleUnit, facts.PrintedUnitPrice, facts.NetAmount, facts.Currency);
        PriceNormalization price;
        try
        {
            price = PriceNormalizer.Normalize(line, attribution, format);
            if (price.Basis == PriceBasis.Pack && format is { DrainedQuantity: > 0m, DrainedUnit: PriceUnit.Gram or PriceUnit.Kilogram })
                price = PriceNormalizer.Normalize(line, attribution, format, PriceBasis.DrainedMass);
        }
        catch (OverflowException)
        {
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.PriceOutsidePrecision);
        }
        if (price.Status == NormalizationStatus.Ineligible) return new(PriceSourceOutcome.Ineligible, PriceSourceReasons.NotAProductLine);
        if (!price.IsKnown) return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.NormalizationUnknown);
        if (!FitsMarketNumeric(price.Numerator, 4) || !FitsMarketNumeric(price.UnitSalePrice, NormalizedPriceScale) ||
            !FitsMarketNumeric(price.NormalizedValue, NormalizedPriceScale) || !FitsMarketNumeric(price.Denominator, NormalizedPriceScale))
            return new(PriceSourceOutcome.PendingReview, PriceSourceReasons.PriceOutsidePrecision);

        if (!facts.Authorized) return new(PriceSourceOutcome.PendingAuthorization, PriceSourceReasons.PriceOptInRequired, price);
        return new(PriceSourceOutcome.Published, PriceSourceReasons.Eligible, price, attribution.SeparablePersonalDiscount is > 0m);
    }

    /// <summary>
    /// False for an amount the extraction could not tie to its row (Unverified) or tied to another row (Conflict). Any value
    /// this policy does not know is treated as untrusted (fail closed).
    /// </summary>
    public static bool AmountTrusted(LineAmountAssociation association) => association is LineAmountAssociation.NotAssessed or
        LineAmountAssociation.Verified or LineAmountAssociation.Manual or LineAmountAssociation.Attested;

    /// <summary>True only for an amount the owner entered (Manual) or explicitly attested (Attested): the owner's word on the amount.</summary>
    public static bool OwnerVouched(LineAmountAssociation association) => association is LineAmountAssociation.Manual or LineAmountAssociation.Attested;

    // Both numeric(18,4) and numeric(24,10) have fourteen integer digits. PostgreSQL rounds ties away from zero.
    private static bool FitsMarketNumeric(decimal? value, int scale) => value is { } amount &&
        decimal.Round(amount, scale, MidpointRounding.AwayFromZero) is > 0m and < MarketNumericExclusiveLimit;

    public static PriceQuality QualityOf(PriceNormalization price) => price.Basis == PriceBasis.Pack ? PriceQuality.PackPrice : PriceQuality.Normalized;

    /// <summary>
    /// Maps the line discounts to the engine attribution. A Personal discount with a known amount is separable (the shelf
    /// price is reconstructed); an unknown origin, unknown inclusion/amount or an unattributed document discount is Unknown.
    /// Reason is set only when no market value can exist; Kind Personal marks a never-separable personal discount.
    /// </summary>
    internal static PriceAttribution Attribute(PriceSourceFacts facts, out string? reason)
        => Attribute(facts.LineDiscounts, facts.UnattributedDocumentDiscount, out reason);

    /// <summary>
    /// The promotion kind (spec 06: Regular, GeneralPromotion, Personal, Unknown) of a line from its discount facts, the same
    /// classification the publication policy applies: no discount on the line and no unattributed document discount is Regular.
    /// </summary>
    public static PromotionKind PromotionOf(IReadOnlyList<LineDiscountFact> lineDiscounts, bool unattributedDocumentDiscount)
        => Attribute(lineDiscounts, unattributedDocumentDiscount, out _).Kind;

    private static PriceAttribution Attribute(IReadOnlyList<LineDiscountFact> lineDiscounts, bool unattributedDocumentDiscount, out string? reason)
    {
        reason = null;
        decimal general = 0m, personal = 0m;
        var unknownOrigin = unattributedDocumentDiscount;
        var personalWithoutAmount = false;
        foreach (var discount in lineDiscounts)
        {
            if (!discount.InclusionKnown) { unknownOrigin = true; continue; }
            if (discount.Origin == DiscountOrigin.Unknown) { unknownOrigin = true; continue; }
            if (discount.SignedAmount is not { } amount || amount == 0m)
            {
                if (discount.Origin == DiscountOrigin.Personal) personalWithoutAmount = true;
                else unknownOrigin = true;
                continue;
            }
            if (discount.Origin == DiscountOrigin.Personal) personal += Math.Abs(amount);
            else general += Math.Abs(amount);
        }
        if (personalWithoutAmount)
        {
            reason = PriceSourceReasons.PersonalDiscountNotSeparable;
            return new PriceAttribution(PromotionKind.Personal);
        }
        if (unknownOrigin)
        {
            reason = PriceSourceReasons.AttributionUnknown;
            return new PriceAttribution(PromotionKind.Unknown);
        }
        if (general > 0m) return new PriceAttribution(PromotionKind.GeneralPromotion, personal > 0m ? personal : null);
        if (personal > 0m) return new PriceAttribution(PromotionKind.Personal, personal);
        return new PriceAttribution(PromotionKind.Regular);
    }

    private static bool TryFormat(FormatFact? fact, out PriceFormatSnapshot? snapshot)
    {
        snapshot = null;
        if (fact is null) return true;
        if (!TryUnit(fact.NetQuantity, fact.NetUnit, out var net) || !TryUnit(fact.DrainedQuantity, fact.DrainedUnit, out var drained)) return false;
        // Per-piece quantity is expressed in the net unit of the format.
        PriceUnit? perPiece = null;
        if (fact.QuantityPerPiece is not null)
        {
            if (!PriceUnitParser.TryParse(fact.NetUnit, out var unit)) return false;
            perPiece = unit;
        }
        snapshot = new PriceFormatSnapshot(fact.NetQuantity, net, fact.DrainedQuantity, drained, fact.PackCount, fact.QuantityPerPiece, perPiece);
        return true;
    }

    private static bool TryUnit(decimal? quantity, string? text, out PriceUnit? unit)
    {
        unit = null;
        if (quantity is null) return true;
        if (!PriceUnitParser.TryParse(text, out var parsed)) return false;
        unit = parsed;
        return true;
    }
}

public static class PriceUnitParser
{
    /// <summary>Printed or catalog unit text (case-insensitive) to a typed unit; anything else is unknown.</summary>
    public static bool TryParse(string? text, out PriceUnit unit)
    {
        unit = default;
        switch (text?.Trim().ToLowerInvariant())
        {
            case "g" or "gr" or "gram" or "grams" or "grammi": unit = PriceUnit.Gram; return true;
            case "kg" or "kilo" or "kilogram" or "kilograms" or "chilo" or "chilogrammi": unit = PriceUnit.Kilogram; return true;
            case "ml" or "milliliter" or "millilitri": unit = PriceUnit.Milliliter; return true;
            case "cl" or "centiliter" or "centilitri": unit = PriceUnit.Centiliter; return true;
            case "l" or "lt" or "liter" or "litre" or "litri" or "litro": unit = PriceUnit.Liter; return true;
            case "pz" or "pc" or "pcs" or "piece" or "pieces" or "pezzo" or "pezzi" or "n" or "nr" or "unit" or "unita": unit = PriceUnit.Piece; return true;
            default: return false;
        }
    }
}
