using System.Reflection;
using bBasket.Domain.Pricing;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>T28: the deterministic, versioned eligibility of a receipt line to become a shared market price (pure policy).</summary>
public sealed class PricePublicationPolicyTests
{
    private static readonly FormatFact Grams400 = new(400m, "g", null, null, null, null);

    private static PriceSourceFacts Eligible(Func<PriceSourceFacts, PriceSourceFacts>? change = null)
    {
        var facts = new PriceSourceFacts
        {
            ReceiptActive = true, RevisionCurrent = true, Reconciled = true, LineKind = PriceLineKind.Product,
            ProductId = Guid.NewGuid(), ProductVerified = true, StoreId = Guid.NewGuid(), StoreVerified = true,
            FormatId = Guid.NewGuid(), FormatVerified = true, Format = Grams400, Currency = "EUR",
            Quantity = 1m, QuantityKnown = true, SaleUnit = "piece", PrintedUnitPrice = 3m, NetAmount = 3m, ShownAmount = 3m, Authorized = true,
            // The eligibility-v2 table below runs with the deploy option on; the suspension (its default) has its own section.
            ExtractedAmountsTrusted = true
        };
        return change is null ? facts : change(facts);
    }

    [Fact]
    public void Verified_confirmed_reconciled_line_with_authorization_is_published_with_its_normalized_price()
    {
        var decision = PricePublicationPolicy.Decide(Eligible());
        Assert.Equal(PriceSourceOutcome.Published, decision.Outcome);
        Assert.Equal("price-norm-v1+eligibility-v2", PricePublicationPolicy.RuleVersion);
        var price = decision.Price!;
        Assert.Equal((PriceBasis.NetMass, PromotionKind.Regular), (price.Basis, price.Promotion));
        Assert.Equal(7.5m, price.NormalizedValue);
        Assert.Equal(PriceQuality.Normalized, PricePublicationPolicy.QualityOf(price));
    }

    [Fact]
    public void Multipack_format_uses_pack_count_times_piece_quantity_once()
    {
        var facts = Eligible(f => f with { Format = new FormatFact(null, "g", null, null, 6, 400m), NetAmount = 3.54m });
        var price = PricePublicationPolicy.Decide(facts).Price!;
        Assert.Equal(1.475m, price.NormalizedValue);
    }

    [Fact]
    public void Without_the_general_opt_in_the_price_is_derived_but_pending_authorization()
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { Authorized = false }));
        Assert.Equal((PriceSourceOutcome.PendingAuthorization, "PriceOptInRequired"), (decision.Outcome, decision.Reason));
        Assert.NotNull(decision.Price);
    }

    [Fact]
    public void Identity_must_be_verified_and_a_suspended_one_is_pending_identity()
    {
        Assert.Equal(("PendingIdentity", "VerifiedIdentityRequired"), Pair(Eligible(f => f with { ProductId = null })));
        Assert.Equal(("PendingIdentity", "VerifiedIdentityRequired"), Pair(Eligible(f => f with { StoreId = null })));
        Assert.Equal(("PendingIdentity", "IdentitySuspended"), Pair(Eligible(f => f with { ProductVerified = false })));
        Assert.Equal(("PendingIdentity", "IdentitySuspended"), Pair(Eligible(f => f with { StoreVerified = false })));
        Assert.Equal(("PendingIdentity", "IdentitySuspended"), Pair(Eligible(f => f with { FormatVerified = false })));
    }

    [Fact]
    public void Receipt_state_discrepancy_and_non_product_lines_never_publish()
    {
        Assert.Equal(("Withdrawn", "ReceiptVoided"), Pair(Eligible(f => f with { ReceiptActive = false })));
        Assert.Equal(("Withdrawn", "ReceiptRevisionSuperseded"), Pair(Eligible(f => f with { RevisionCurrent = false })));
        Assert.Equal(("Ineligible", "ReceiptDiscrepancy"), Pair(Eligible(f => f with { Reconciled = false })));
        foreach (var kind in new[] { PriceLineKind.Return, PriceLineKind.Service, PriceLineKind.Deposit })
            Assert.Equal(("Ineligible", "NotAProductLine"), Pair(Eligible(f => f with { LineKind = kind })));
    }

    [Fact]
    public void Unknown_price_quantity_unit_or_currency_stay_in_review()
    {
        Assert.Equal(("PendingReview", "PriceUnknown"), Pair(Eligible(f => f with { NetAmount = null })));
        Assert.Equal(("PendingReview", "PriceUnknown"), Pair(Eligible(f => f with { NetAmount = 0m })));
        Assert.Equal(("PendingReview", "QuantityUncertain"), Pair(Eligible(f => f with { QuantityKnown = false })));
        Assert.Equal(("PendingReview", "QuantityUncertain"), Pair(Eligible(f => f with { Quantity = null })));
        Assert.Equal(("PendingReview", "SaleUnitUnknown"), Pair(Eligible(f => f with { SaleUnit = "scatola" })));
        Assert.Equal(("PendingReview", "CurrencyUnknown"), Pair(Eligible(f => f with { Currency = null })));
        Assert.Equal(("PendingReview", "FormatUnitUnknown"), Pair(Eligible(f => f with { Format = new FormatFact(400m, "xyz", null, null, null, null) })));
    }

    [Fact]
    public void Unknown_attribution_and_unseparable_personal_discount_have_no_market_value()
    {
        var unknown = Eligible(f => f with { LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.Unknown)] });
        Assert.Equal(("PendingReview", "AttributionUnknown"), Pair(unknown));
        Assert.Null(PricePublicationPolicy.Decide(unknown).Price);
        var unknownInclusion = Eligible(f => f with { LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.General, InclusionKnown: false)] });
        Assert.Equal(("PendingReview", "AttributionUnknown"), Pair(unknownInclusion));
        var personal = Eligible(f => f with { LineDiscounts = [new LineDiscountFact(null, DiscountOrigin.Personal)] });
        Assert.Equal(("Ineligible", "PersonalDiscountNotSeparable"), Pair(personal));
        Assert.Equal(("PendingReview", "AttributionUnknown"), Pair(Eligible(f => f with { UnattributedDocumentDiscount = true })));
    }

    [Fact]
    public void Separable_personal_discount_is_added_back_and_general_promotion_keeps_the_realized_price()
    {
        var personal = PricePublicationPolicy.Decide(Eligible(f => f with
        {
            NetAmount = 2.5m, LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.Personal)]
        }));
        Assert.Equal(PriceSourceOutcome.Published, personal.Outcome);
        Assert.Equal((3.0m, PromotionKind.Personal), (personal.Price!.Numerator, personal.Price.Promotion));

        var promo = PricePublicationPolicy.Decide(Eligible(f => f with
        {
            NetAmount = 2.5m, LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.General)]
        }));
        Assert.Equal((2.5m, PromotionKind.GeneralPromotion), (promo.Price!.Numerator, promo.Price.Promotion));

        var both = PricePublicationPolicy.Decide(Eligible(f => f with
        {
            NetAmount = 2.0m, LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.General), new LineDiscountFact(-0.5m, DiscountOrigin.Personal)]
        }));
        Assert.Equal((2.5m, PromotionKind.GeneralPromotion), (both.Price!.Numerator, both.Price.Promotion));
        Assert.True(both.PersonalDiscountSeparated);
    }

    [Fact]
    public void Pack_price_is_allowed_with_unknown_format_and_flagged_as_pack_quality()
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { FormatId = null, FormatVerified = false, Format = null }));
        Assert.Equal(PriceSourceOutcome.Published, decision.Outcome);
        Assert.Equal(PriceBasis.Pack, decision.Price!.Basis);
        Assert.Equal(PriceQuality.PackPrice, PricePublicationPolicy.QualityOf(decision.Price));
        Assert.Null(decision.Price.PhysicalTotalQuantity);
    }

    [Fact]
    public void Variable_weight_sale_normalizes_without_a_format()
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with
        {
            FormatId = null, FormatVerified = false, Format = null, SaleUnit = "kg", Quantity = 0.8m, NetAmount = 4.8m
        }));
        Assert.Equal(6m, decision.Price!.NormalizedValue);
        Assert.Equal(PriceBasis.NetMass, decision.Price.Basis);
    }

    [Fact]
    public void Drained_weight_is_used_as_its_own_basis_when_it_is_the_only_physical_quantity()
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { Format = new FormatFact(null, null, 300m, "g", null, null) }));
        Assert.Equal(PriceSourceOutcome.Published, decision.Outcome);
        Assert.Equal((PriceBasis.DrainedMass, 10m), (decision.Price!.Basis, decision.Price.NormalizedValue));
    }

    [Fact]
    public void An_out_of_range_derived_price_leaves_the_confirmed_purchase_pending_review()
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { Quantity = 0.000001m, NetAmount = 999_999_999m }));
        Assert.Equal(("PendingReview", "PriceOutsidePrecision"), (decision.Outcome.ToString(), decision.Reason));
    }

    // ---- ADR-36 eligibility-v2: amount association gating (decisions D2, D4) ----------------------------------------

    [Theory]
    [InlineData(LineAmountAssociation.Verified)]
    [InlineData(LineAmountAssociation.Manual)]
    [InlineData(LineAmountAssociation.Attested)]
    public void Verified_edited_or_attested_amounts_follow_the_ordinary_rules(LineAmountAssociation association)
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = association }));
        Assert.Equal((PriceSourceOutcome.Published, "Eligible"), (decision.Outcome, decision.Reason));
        Assert.Equal(PricePublicationPolicy.Decide(Eligible()).Price!.NormalizedValue, decision.Price!.NormalizedValue);
    }

    [Theory]
    [InlineData(LineAmountAssociation.Unverified)]
    [InlineData(LineAmountAssociation.Conflict)]
    public void Unverified_or_conflicting_amounts_stay_private_pending_review_without_a_price(LineAmountAssociation association)
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = association }));
        Assert.Equal((PriceSourceOutcome.PendingReview, "AmountAssociationUnverified"), (decision.Outcome, decision.Reason));
        Assert.Null(decision.Price);
        Assert.False(decision.IsPublished);
        // Not even without the opt-in: review comes before authorization, so nothing is derived for later publication.
        Assert.Equal(("PendingReview", "AmountAssociationUnverified"), Pair(Eligible(f => f with { AmountAssociation = association, Authorized = false })));
    }

    [Fact]
    public void History_not_assessed_keeps_exactly_the_eligibility_v1_decision()
    {
        // The default of the facts is NotAssessed: every v1 case above already runs through it. Spot-check a few outcomes again.
        Assert.Equal(LineAmountAssociation.NotAssessed, Eligible().AmountAssociation);
        foreach (var change in new Func<PriceSourceFacts, PriceSourceFacts>[]
                 {
                     f => f, f => f with { Authorized = false }, f => f with { ProductId = null }, f => f with { Reconciled = false },
                     f => f with { NetAmount = null }, f => f with { LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.Unknown)] }
                 })
        {
            var legacy = PricePublicationPolicy.Decide(Eligible(change));
            var verified = PricePublicationPolicy.Decide(Eligible(change) with { AmountAssociation = LineAmountAssociation.Verified });
            Assert.Equal((legacy.Outcome, legacy.Reason, legacy.Price?.NormalizedValue), (verified.Outcome, verified.Reason, verified.Price?.NormalizedValue));
        }
    }

    [Fact]
    public void Receipt_state_and_identity_are_reported_before_the_amount_association()
    {
        Assert.Equal(("Withdrawn", "ReceiptVoided"), Pair(Eligible(f => f with { ReceiptActive = false, AmountAssociation = LineAmountAssociation.Conflict })));
        Assert.Equal(("Ineligible", "ReceiptDiscrepancy"), Pair(Eligible(f => f with { Reconciled = false, AmountAssociation = LineAmountAssociation.Unverified })));
        Assert.Equal(("PendingIdentity", "VerifiedIdentityRequired"),
            Pair(Eligible(f => f with { ProductId = null, AmountAssociation = LineAmountAssociation.Unverified })));
    }

    [Fact]
    public void An_unknown_association_value_is_never_trusted()
        => Assert.Equal(("PendingReview", "AmountAssociationUnverified"), Pair(Eligible(f => f with { AmountAssociation = (LineAmountAssociation)99 })));

    [Fact]
    public void Every_reason_the_policy_returns_is_a_listed_source_reason_with_an_advice_rule()
    {
        // One change per branch of Decide (and of the discount attribution): the reasons reached must be exactly the listed ones
        // the policy owns, so a reason declared or returned elsewhere fails here instead of reaching the owner without advice.
        var changes = new Func<PriceSourceFacts, PriceSourceFacts>[]
        {
            f => f, f => f with { ReceiptActive = false }, f => f with { RevisionCurrent = false }, f => f with { Reconciled = false },
            f => f with { LineKind = PriceLineKind.Return }, f => f with { ProductId = null }, f => f with { ProductVerified = false },
            f => f with { AmountAssociation = LineAmountAssociation.Unverified }, f => f with { Currency = null },
            f => f with { QuantityKnown = false }, f => f with { SaleUnit = "scatola" }, f => f with { NetAmount = null },
            f => f with { LineDiscounts = [new LineDiscountFact(null, DiscountOrigin.Personal)] },
            f => f with { LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.Unknown)] },
            f => f with { Format = new FormatFact(400m, "xyz", null, null, null, null) },
            f => f with { Format = new FormatFact(1000m, "g", null, null, 6, 400m) },
            f => f with { Quantity = 0.000001m, NetAmount = 999_999_999m }, f => f with { Authorized = false },
            f => f with { ExtractedAmountsTrusted = false },
            f => f with { ExtractedAmountsTrusted = false, LineDiscounts = [new LineDiscountFact(-0.5m, DiscountOrigin.General)] },
            f => f with { ExtractedAmountsTrusted = false, OtherLineComponents = true }
        };
        var reasons = changes.Select(change => PricePublicationPolicy.Decide(Eligible(change)).Reason).Distinct().Order().ToArray();

        Assert.All(reasons, reason => Assert.True(PriceSourceAdvice.Rules.ContainsKey(reason), reason));
        // Evaluating and MarketDerivationPending are written by the projection and the T28 migration, never by the policy.
        Assert.Equal(PriceSourceReasons.All.Except([PriceSourceReasons.Evaluating, PriceSourceReasons.MarketDerivationPending]).Order(), reasons);
        // The policy declares only its versions: a new reason constant belongs in PriceSourceReasons (and in PriceSourceAdvice.Rules).
        var constants = typeof(PricePublicationPolicy).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true, FieldType.Name: nameof(String) }).Select(field => field.Name).Order().ToArray();
        Assert.Equal([nameof(PricePublicationPolicy.PolicyVersion), nameof(PricePublicationPolicy.RuleVersion)], constants);
    }

    // ---- ADR-36 addendum (2026-12-09): automatic publication suspended until R1, R2 and R3 are closed ----------------------

    [Fact]
    public void Facts_that_do_not_say_otherwise_never_trust_an_extracted_amount()
    {
        var facts = new PriceSourceFacts { ReceiptActive = true, RevisionCurrent = true, Reconciled = true, LineKind = PriceLineKind.Product };
        Assert.False(facts.ExtractedAmountsTrusted);
    }

    [Theory]
    [InlineData(LineAmountAssociation.Verified)]
    [InlineData(LineAmountAssociation.NotAssessed)]
    public void Suspended_extracted_and_history_amounts_stay_private_pending_review_without_a_price(LineAmountAssociation association)
    {
        var decision = PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = association, ExtractedAmountsTrusted = false }));
        Assert.Equal((PriceSourceOutcome.PendingReview, PriceSourceReasons.AutomaticPublicationSuspended), (decision.Outcome, decision.Reason));
        Assert.Null(decision.Price);
        Assert.False(decision.IsPublished);
        // Nothing is derived for a later grant either: the review comes before the authorization.
        Assert.Equal(("PendingReview", "AutomaticPublicationSuspended"),
            Pair(Eligible(f => f with { AmountAssociation = association, ExtractedAmountsTrusted = false, Authorized = false })));
        Assert.Equal([PriceSourceAdvice.ReviewReceipt], PriceSourceAdvice.For(decision.Reason, new PriceSourceAdviceFacts(false, false, true, true)));
    }

    [Theory]
    [InlineData(LineAmountAssociation.Manual)]
    [InlineData(LineAmountAssociation.Attested)]
    public void Suspended_mode_still_publishes_the_amounts_the_owner_entered_or_attested(LineAmountAssociation association)
    {
        var held = PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = association, ExtractedAmountsTrusted = false }));
        var trusted = PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = association }));
        Assert.Equal((PriceSourceOutcome.Published, "Eligible"), (held.Outcome, held.Reason));
        Assert.Equal(trusted.Price!.NormalizedValue, held.Price!.NormalizedValue);
    }

    [Fact]
    public void Suspended_mode_keeps_the_eligibility_v2_reasons_of_unverified_lines_and_the_earlier_gates()
    {
        foreach (var association in new[] { LineAmountAssociation.Unverified, LineAmountAssociation.Conflict, (LineAmountAssociation)99 })
            Assert.Equal(("PendingReview", "AmountAssociationUnverified"),
                Pair(Eligible(f => f with { AmountAssociation = association, ExtractedAmountsTrusted = false })));
        Assert.Equal(("Ineligible", "ReceiptDiscrepancy"),
            Pair(Eligible(f => f with { Reconciled = false, AmountAssociation = LineAmountAssociation.Verified, ExtractedAmountsTrusted = false })));
        Assert.Equal(("PendingIdentity", "VerifiedIdentityRequired"),
            Pair(Eligible(f => f with { ProductId = null, AmountAssociation = LineAmountAssociation.Verified, ExtractedAmountsTrusted = false })));
        // An owner amount still goes through every later gate: the suspension never lifts one.
        Assert.Equal(("PendingReview", "QuantityUncertain"),
            Pair(Eligible(f => f with { QuantityKnown = false, AmountAssociation = LineAmountAssociation.Attested, ExtractedAmountsTrusted = false })));
        Assert.Equal(("PendingAuthorization", "PriceOptInRequired"),
            Pair(Eligible(f => f with { Authorized = false, AmountAssociation = LineAmountAssociation.Manual, ExtractedAmountsTrusted = false })));
    }

    [Theory]
    [InlineData(LineAmountAssociation.Manual, DiscountOrigin.General)]
    [InlineData(LineAmountAssociation.Attested, DiscountOrigin.General)]
    [InlineData(LineAmountAssociation.Manual, DiscountOrigin.Personal)]
    [InlineData(LineAmountAssociation.Verified, DiscountOrigin.Unknown)]
    [InlineData(LineAmountAssociation.Unverified, DiscountOrigin.General)]
    public void Suspended_mode_holds_every_line_whose_net_depends_on_a_line_discount(LineAmountAssociation association, DiscountOrigin origin)
    {
        // Review F2 (2026-12-09): the discount is extracted and nobody can enter or attest it, so the owner's word on the line amount
        // does not cover the net. The price stays private (no value derived), with a reason the owner can read.
        var discounted = (Func<PriceSourceFacts, PriceSourceFacts>)(f => f with
        {
            AmountAssociation = association, NetAmount = 1.20m, LineDiscounts = [new LineDiscountFact(-1.80m, origin)]
        });
        var held = PricePublicationPolicy.Decide(Eligible(f => discounted(f) with { ExtractedAmountsTrusted = false }));
        Assert.Equal((PriceSourceOutcome.PendingReview, PriceSourceReasons.DiscountPublicationSuspended), (held.Outcome, held.Reason));
        Assert.Null(held.Price);
        Assert.Equal([PriceSourceAdvice.None], PriceSourceAdvice.For(held.Reason, new PriceSourceAdviceFacts(false, false, true, true)));
        // Option on: exactly the eligibility-v2 decision, whatever it is for this discount.
        Assert.NotEqual(PriceSourceReasons.DiscountPublicationSuspended, PricePublicationPolicy.Decide(Eligible(discounted)).Reason);
    }

    [Theory]
    [InlineData(LineAmountAssociation.Manual, 1.20, true)]
    [InlineData(LineAmountAssociation.Attested, 3.40, true)]
    [InlineData(LineAmountAssociation.Manual, 1.20, false)]
    [InlineData(LineAmountAssociation.Attested, 3.40, false)]
    public void Suspended_mode_holds_a_line_whose_net_is_not_the_amount_the_owner_vouched_for(LineAmountAssociation association, double net,
        bool otherComponent)
    {
        // Re-review N1 (2026-12-10): a rounding tied to the line (or any other reason the net is not the shown 3.00) must not reach
        // the market as the owner's price, and not as a regular price either.
        var facts = (Func<PriceSourceFacts, PriceSourceFacts>)(f => f with
        {
            AmountAssociation = association, NetAmount = (decimal)net, OtherLineComponents = otherComponent
        });
        var held = PricePublicationPolicy.Decide(Eligible(f => facts(f) with { ExtractedAmountsTrusted = false }));
        Assert.Equal((PriceSourceOutcome.PendingReview, PriceSourceReasons.AdjustmentPublicationSuspended), (held.Outcome, held.Reason));
        Assert.Null(held.Price);
        Assert.Equal([PriceSourceAdvice.None], PriceSourceAdvice.For(held.Reason, new PriceSourceAdviceFacts(false, false, true, true)));
        // Option on: eligibility-v2 unchanged (the net is published as before).
        Assert.Equal(("Published", "Eligible"), Pair(Eligible(facts)));
    }

    [Fact]
    public void Suspended_mode_holds_a_line_when_the_caller_does_not_say_which_amount_it_shows()
    {
        // Fail closed: a caller that forgets the shown amount never publishes in the suspended mode.
        Assert.Equal(("PendingReview", "AdjustmentPublicationSuspended"), Pair(Eligible(f => f with
        {
            AmountAssociation = LineAmountAssociation.Manual, ShownAmount = null, ExtractedAmountsTrusted = false
        })));
    }

    [Fact]
    public void Suspended_mode_does_not_hold_an_owner_amount_for_a_document_discount_or_a_line_without_discounts()
    {
        Assert.Equal(("Published", "Eligible"),
            Pair(Eligible(f => f with { AmountAssociation = LineAmountAssociation.Manual, ExtractedAmountsTrusted = false })));
        // A document discount of unknown attribution keeps its eligibility-v2 reason: it is not a line discount.
        Assert.Equal(PricePublicationPolicy.Decide(Eligible(f => f with { AmountAssociation = LineAmountAssociation.Manual, UnattributedDocumentDiscount = true })).Reason,
            PricePublicationPolicy.Decide(Eligible(f => f with
            {
                AmountAssociation = LineAmountAssociation.Manual, UnattributedDocumentDiscount = true, ExtractedAmountsTrusted = false
            })).Reason);
    }

    [Fact]
    public void With_the_option_on_every_decision_is_exactly_the_eligibility_v2_one()
    {
        // Same facts, option on: the decision depends only on the eligibility-v2 rules (the table above), for every association.
        foreach (var association in Enum.GetValues<LineAmountAssociation>())
        foreach (var change in new Func<PriceSourceFacts, PriceSourceFacts>[]
                 {
                     f => f, f => f with { Authorized = false }, f => f with { ProductId = null }, f => f with { Reconciled = false },
                     f => f with { NetAmount = null }, f => f with { QuantityKnown = false }
                 })
        {
            var on = PricePublicationPolicy.Decide(Eligible(change) with { AmountAssociation = association });
            // eligibility-v2: receipt state and identity first; then an Unverified/Conflict amount is held; otherwise the v1 rules.
            var facts = Eligible(change);
            var earlierGate = !facts.Reconciled || facts.ProductId is null;
            var expected = earlierGate || PricePublicationPolicy.AmountTrusted(association)
                ? PricePublicationPolicy.Decide(facts)
                : new PriceSourceDecision(PriceSourceOutcome.PendingReview, PriceSourceReasons.AmountAssociationUnverified);
            Assert.Equal((expected.Outcome, expected.Reason, expected.Price?.NormalizedValue), (on.Outcome, on.Reason, on.Price?.NormalizedValue));
        }
        Assert.Equal("price-norm-v1+eligibility-v2", PricePublicationPolicy.RuleVersion);
    }

    [Theory]
    [InlineData("g", PriceUnit.Gram)]
    [InlineData(" KG ", PriceUnit.Kilogram)]
    [InlineData("ml", PriceUnit.Milliliter)]
    [InlineData("cl", PriceUnit.Centiliter)]
    [InlineData("lt", PriceUnit.Liter)]
    [InlineData("Piece", PriceUnit.Piece)]
    [InlineData("pz", PriceUnit.Piece)]
    public void Unit_text_is_parsed_case_insensitively(string text, PriceUnit expected)
    {
        Assert.True(PriceUnitParser.TryParse(text, out var unit));
        Assert.Equal(expected, unit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("scatola")]
    public void Other_unit_text_is_unknown(string? text) => Assert.False(PriceUnitParser.TryParse(text, out _));

    private static (string, string) Pair(PriceSourceFacts facts)
    {
        var decision = PricePublicationPolicy.Decide(facts);
        return (decision.Outcome.ToString(), decision.Reason);
    }
}
