using System.Reflection;
using bBasket.Domain.Pricing;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>R3-M4: every stored reason has exactly one advice rule, and the advice depends on the current facts.</summary>
public sealed class PriceSourceAdviceTests
{
    private static readonly PriceSourceAdviceFacts[] AllFacts =
        (from missingProduct in new[] { false, true }
         from missingStore in new[] { false, true }
         from verified in new[] { false, true }
         from sharing in new[] { false, true }
         select new PriceSourceAdviceFacts(missingProduct, missingStore, verified, sharing)).ToArray();

    [Fact]
    public void Every_reason_constant_is_listed_and_mapped_to_known_actions_for_every_fact_combination()
    {
        var constants = typeof(PriceSourceReasons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true, FieldType.Name: nameof(String) }).Select(field => (string)field.GetRawConstantValue()!).Order().ToArray();
        Assert.Equal(constants, PriceSourceReasons.All.Order().ToArray());
        Assert.Equal(constants, PriceSourceAdvice.Rules.Keys.Order().ToArray());
        var actions = typeof(PriceSourceAdvice).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!).Order().ToArray();
        Assert.Equal(actions, PriceSourceAdvice.Actions.Order().ToArray());

        foreach (var reason in PriceSourceReasons.All)
            foreach (var facts in AllFacts)
            {
                var advice = PriceSourceAdvice.For(reason, facts);
                Assert.NotEmpty(advice);
                Assert.All(advice, action => Assert.Contains(action, PriceSourceAdvice.Actions));
                Assert.Equal(advice.Length, advice.Distinct().Count());
            }
    }

    [Fact]
    public void Advice_follows_the_current_facts_not_only_the_stored_reason()
    {
        PriceSourceAdviceFacts Facts(bool missingProduct = false, bool missingStore = false, bool verified = false, bool sharing = false)
            => new(missingProduct, missingStore, verified, sharing);

        Assert.Equal(["EnableSharing"], PriceSourceAdvice.For(PriceSourceReasons.PriceOptInRequired, Facts()));
        Assert.Equal(["Reevaluate"], PriceSourceAdvice.For(PriceSourceReasons.PriceOptInRequired, Facts(sharing: true)));
        Assert.Equal(["ProposeOrLinkProduct", "AssociateStore"],
            PriceSourceAdvice.For(PriceSourceReasons.VerifiedIdentityRequired, Facts(missingProduct: true, missingStore: true)));
        Assert.Equal(["AssociateStore"], PriceSourceAdvice.For(PriceSourceReasons.VerifiedIdentityRequired, Facts(missingStore: true)));
        Assert.Equal(["WaitForCuratorReview"], PriceSourceAdvice.For(PriceSourceReasons.VerifiedIdentityRequired, Facts()));
        Assert.Equal(["Reevaluate"], PriceSourceAdvice.For(PriceSourceReasons.VerifiedIdentityRequired, Facts(verified: true)));
        Assert.Equal(["WaitForCuratorReview"], PriceSourceAdvice.For(PriceSourceReasons.IdentitySuspended, Facts()));
        Assert.Equal(["Reevaluate"], PriceSourceAdvice.For(PriceSourceReasons.IdentitySuspended, Facts(verified: true)));
        Assert.Equal(["Reevaluate"], PriceSourceAdvice.For(PriceSourceReasons.Evaluating, Facts()));
        Assert.Equal(["CorrectQuantity"], PriceSourceAdvice.For(PriceSourceReasons.QuantityUncertain, Facts(verified: true, sharing: true)));
        // EV (ADR-36): an unverified amount sends the owner to the receipt to edit or confirm the line amount, whatever the facts.
        Assert.Equal(["ReviewReceipt"], PriceSourceAdvice.For(PriceSourceReasons.AmountAssociationUnverified, Facts()));
        Assert.Equal(["ReviewReceipt"], PriceSourceAdvice.For(PriceSourceReasons.AmountAssociationUnverified, Facts(verified: true, sharing: true)));
        Assert.Equal(["None"], PriceSourceAdvice.For("SomethingNew", Facts()));
        Assert.Equal(["None"], PriceSourceAdvice.For(null, Facts()));
    }

}
