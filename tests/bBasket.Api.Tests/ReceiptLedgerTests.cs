using bBasket.Domain.Receipts;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class ReceiptLedgerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Counted_and_included_promotions_both_reconcile_without_double_counting(bool included)
    {
        var lineId = Guid.NewGuid();
        var purchase = Component("purchase", included ? 8m : 10m, lineId: lineId);
        var discount = Component("discount", -2m, LedgerComponentKind.Discount, lineId);
        if (included)
        {
            discount = discount with
            {
                Inclusion = LedgerInclusion.IncludedInOther, LineVersionId = null,
                ParentComponentId = purchase.Id, Reason = "Net price on line"
            };
        }

        var result = ReceiptLedger.Evaluate(Input(8m, purchase, discount) with
        {
            Lines = [new(lineId, LedgerLineKind.Product, 1m, 10m, purchase.SignedAmount)]
        });

        Assert.Equal(LedgerStatus.Reconciled, result.Status);
        Assert.True(result.CanConfirmNormally);
        Assert.Equal(8m, result.ComputedDue);
        Assert.Equal(8m, result.LineAmounts[lineId].NetAmount);
        Assert.Equal(10m, result.LineAmounts[lineId].CalculatedExtension);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Document_discount_is_left_unallocated()
    {
        var lineId = Guid.NewGuid();
        var baseAmount = Component("purchase", 10m, lineId: lineId);
        var discount = Component("document-coupon", -2m, LedgerComponentKind.Discount);
        var result = ReceiptLedger.Evaluate(Input(8m, baseAmount, discount) with
        {
            Lines = [new(lineId, LedgerLineKind.Product, null, null, 10m)]
        });

        Assert.Equal(LedgerStatus.Reconciled, result.Status);
        Assert.Equal(8m, result.ComputedDue);
        Assert.Equal(10m, result.LineAmounts[lineId].NetAmount);
    }

    [Fact]
    public void Voucher_and_card_enter_only_the_applied_payment_total()
    {
        var result = ReceiptLedger.Evaluate(Input(45.28m, Component("purchase", 45.28m)) with
        {
            Payments = [new(AppliedAmount: 5m), new(AppliedAmount: 40.28m)],
            PaymentsComplete = true
        });

        Assert.Equal(LedgerStatus.Reconciled, result.Status);
        Assert.Equal(45.28m, result.ComputedDue);
        Assert.Equal(45.28m, result.AppliedPaymentTotal);
    }

    [Fact]
    public void Paid_sum_is_compared_when_complete()
    {
        var input = Input(45.28m, Component("purchase", 45.28m)) with { Payments = [new(5m)] };

        var partial = ReceiptLedger.Evaluate(input);
        Assert.Equal(LedgerStatus.Reconciled, partial.Status);
        Assert.Equal(5m, partial.AppliedPaymentTotal);
        // While payments may be missing the shortfall is not a mismatch, but the reconciliation is reported as not verifiable.
        Assert.Contains(partial.Issues, issue => issue.Code == LedgerIssueCode.IncompletePayments &&
            issue.Severity == LedgerIssueSeverity.Warning && issue.ExpectedAmount == 45.28m && issue.ActualAmount == 5m);
        Assert.DoesNotContain(partial.Issues, issue => issue.Code == LedgerIssueCode.PaymentMismatch);

        var complete = ReceiptLedger.Evaluate(input with { PaymentsComplete = true });
        Assert.Equal(LedgerStatus.NeedsReview, complete.Status);
        Assert.Contains(complete.Issues, issue => issue.Code == LedgerIssueCode.PaymentMismatch &&
            issue.ExpectedAmount == 45.28m && issue.ActualAmount == 5m);
    }

    [Fact]
    public void Applied_payments_above_the_due_are_a_mismatch_even_while_payments_are_incomplete()
    {
        // The payment detail repeated in a footer and counted again: 3 + 1 + 3 + 1 applied against 4 due.
        var input = Input(4m, Component("purchase", 4m)) with { Payments = [new(3m), new(1m), new(3m), new(1m)] };
        var result = ReceiptLedger.Evaluate(input);
        Assert.Equal(LedgerStatus.NeedsReview, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.PaymentMismatch &&
            issue.ExpectedAmount == 4m && issue.ActualAmount == 8m);
        Assert.False(result.CanConfirmNormally);

        // The payment detail named once as information: 3 + 1 = 4 reconciles.
        Assert.Equal(LedgerStatus.Reconciled, ReceiptLedger.Evaluate(input with { Payments = [new(3m), new(1m)] }).Status);
    }

    [Fact]
    public void A_purchase_line_without_amount_needs_review_and_never_enters_the_due()
    {
        var lineId = Guid.NewGuid();
        var unreadable = Component("unreadable", null, lineId: lineId) with { Inclusion = LedgerInclusion.Unknown };
        var result = ReceiptLedger.Evaluate(Input(1.50m, Component("purchase", 1.50m), unreadable) with
        {
            Lines = [new(lineId, LedgerLineKind.Product, null, null, null)]
        });
        Assert.Equal(LedgerStatus.NeedsReview, result.Status);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.MissingLineAmount);
        Assert.Equal(1.50m, result.ComputedDue);
        Assert.False(result.CanConfirmNormally);
    }

    [Fact]
    public void Return_has_positive_quantity_and_signed_fiscal_amount_and_cash_change_does_not_enter_due()
    {
        var lineId = Guid.NewGuid();
        var purchase = Component("purchase", 10m);
        var returned = Component("return", -1.01m, LedgerComponentKind.Return, lineId);
        var input = Input(8.99m, purchase, returned) with
        {
            Lines = [new(lineId, LedgerLineKind.Return, 1m, 1.005m, -1.01m)],
            Payments = [new(AppliedAmount: 8.99m, Tendered: 20m, Change: 11.01m)],
            PaymentsComplete = true
        };

        var result = ReceiptLedger.Evaluate(input);
        Assert.Equal(LedgerStatus.Reconciled, result.Status);
        Assert.Equal(8.99m, result.ComputedDue);
        Assert.Equal(8.99m, result.AppliedPaymentTotal);
        Assert.Equal(-1.01m, result.LineAmounts[lineId].NetAmount);
        Assert.Equal(-1.01m, result.LineAmounts[lineId].CalculatedExtension);

        var badChange = ReceiptLedger.Evaluate(input with { Payments = [new(8.99m, 20m, 11m)] });
        Assert.Contains(badChange.Issues, issue => issue.Code == LedgerIssueCode.PaymentMismatch);
        Assert.False(badChange.CanConfirmNormally);

        var missingQuantity = ReceiptLedger.Evaluate(input with
        {
            Lines = [input.Lines[0] with { Quantity = null }]
        });
        Assert.Contains(missingQuantity.Issues, issue => issue.Code == LedgerIssueCode.InvalidQuantity);
        Assert.False(missingQuantity.CanConfirmNormally);
    }

    [Fact]
    public void Explicit_rounding_covers_weighted_total_only_once()
    {
        var lineId = Guid.NewGuid();
        var purchase = Component("weighted-purchase", 1.01m, lineId: lineId);
        var rounding = Component("printed-rounding", -0.01m, LedgerComponentKind.Rounding);
        var refundedDeposit = Component("printed-deposit-refund", -0.20m, LedgerComponentKind.Deposit);
        var result = ReceiptLedger.Evaluate(Input(0.80m, purchase, rounding, refundedDeposit) with
        {
            Lines = [new(lineId, LedgerLineKind.Product, 0.335m, 3m, 1.01m)]
        });

        Assert.Equal(LedgerStatus.Reconciled, result.Status);
        Assert.Equal(0.80m, result.ComputedDue);
        Assert.Equal(1.01m, result.LineAmounts[lineId].CalculatedExtension);
        Assert.Equal(1.01m, result.LineAmounts[lineId].NetAmount);
    }

    [Fact]
    public void One_cent_mismatch_requires_review_and_never_synthesizes_rounding()
    {
        var result = ReceiptLedger.Evaluate(Input(8.01m, Component("purchase", 8m)));

        Assert.Equal(LedgerStatus.NeedsReview, result.Status);
        Assert.False(result.CanConfirmNormally);
        Assert.True(result.CanConfirmWithException);
        Assert.Equal(8m, result.ComputedDue);
        Assert.Equal(-0.01m, result.DeclaredTotalDifference);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.TotalMismatch);
    }

    [Fact]
    public void Unknown_inclusion_and_incomplete_coverage_block_an_exact_due()
    {
        var unknown = Component("illegible", null, LedgerComponentKind.Unknown) with
        {
            Inclusion = LedgerInclusion.Unknown
        };
        var result = ReceiptLedger.Evaluate(Input(8m, Component("purchase", 8m), unknown) with
        {
            CoverageComplete = false
        });

        Assert.Equal(LedgerStatus.NeedsReview, result.Status);
        Assert.Equal(8m, result.ComputedDue);
        Assert.Equal(0m, result.DeclaredTotalDifference);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.UnknownEconomicKind);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.IncompleteCoverage);
    }

    [Fact]
    public void Missing_or_mismatching_line_amount_does_not_get_replaced_by_extension()
    {
        var lineId = Guid.NewGuid();
        var purchase = Component("purchase", 3.55m, lineId: lineId);
        var input = Input(3.55m, purchase) with
        {
            Lines = [new(lineId, LedgerLineKind.Product, 6m, 0.59m, 3.55m)]
        };
        var mismatch = ReceiptLedger.Evaluate(input);
        Assert.Equal(LedgerStatus.NeedsReview, mismatch.Status);
        Assert.Equal(3.55m, mismatch.ComputedDue);
        Assert.Equal(3.54m, mismatch.LineAmounts[lineId].CalculatedExtension);
        Assert.Contains(mismatch.Issues, issue => issue.Code == LedgerIssueCode.QuantityPriceMismatch);

        var missing = ReceiptLedger.Evaluate(input with
        {
            Components = [purchase with { Inclusion = LedgerInclusion.Unknown, SignedAmount = null }],
            Lines = [input.Lines[0] with { FiscalAmount = null }]
        });
        Assert.Null(missing.ComputedDue);
        Assert.Null(missing.LineAmounts[lineId].NetAmount);
        Assert.Equal(3.54m, missing.LineAmounts[lineId].CalculatedExtension);
        Assert.Contains(missing.Issues, issue => issue.Code == LedgerIssueCode.MissingLineAmount);
    }

    [Fact]
    public void Duplicate_canonical_event_is_rejected_even_with_distinct_fragments()
    {
        var first = Component("purchase", 4m);
        var second = Component("purchase", 4m);
        var result = ReceiptLedger.Evaluate(Input(8m, first, second));

        Assert.Equal(LedgerStatus.Invalid, result.Status);
        Assert.Null(result.ComputedDue);
        Assert.Contains(result.Issues, issue => issue.Code == LedgerIssueCode.DuplicateCanonicalEvent);

        var repeatedPurchase = ReceiptLedger.Evaluate(Input(8m, first, second with { EventKey = "purchase-2" }));
        Assert.Equal(LedgerStatus.Reconciled, repeatedPurchase.Status);
        Assert.Equal(8m, repeatedPurchase.ComputedDue);
    }

    [Fact]
    public void Counted_source_can_only_be_shared_via_disjoint_verified_allocations()
    {
        var first = Component("purchase", 4m);
        var second = Component("service", 4m, LedgerComponentKind.Service) with
        {
            PrimarySourceFragmentId = first.PrimarySourceFragmentId,
            SourceAllocation = 1
        };
        var input = Input(8m, first, second);
        var overlap = ReceiptLedger.Evaluate(input);
        Assert.Equal(LedgerStatus.Invalid, overlap.Status);
        Assert.Null(overlap.ComputedDue);
        Assert.Contains(overlap.Issues, issue => issue.Code == LedgerIssueCode.DuplicateEconomicSource);

        var split = input with { Components = [first with { SourceAllocation = 0 }, second] };
        Assert.Contains(ReceiptLedger.Evaluate(split).Issues, issue => issue.Code == LedgerIssueCode.InvalidSourceAllocation);

        var verified = ReceiptLedger.Evaluate(split with { Fragments = [new(first.PrimarySourceFragmentId, LedgerFragmentKind.Economic, 8m)] });
        Assert.Equal(LedgerStatus.Reconciled, verified.Status);
        Assert.Equal(8m, verified.ComputedDue);
    }

    [Fact]
    public void Additional_evidence_must_be_distinct_and_inside_the_snapshot()
    {
        var description = new LedgerFragment(Guid.NewGuid(), LedgerFragmentKind.Economic);
        var quantity = new LedgerFragment(Guid.NewGuid(), LedgerFragmentKind.Economic);
        var purchase = Component("purchase", 3.54m) with { AdditionalEvidence = [description.Id, quantity.Id] };
        var input = Input(3.54m, purchase);

        Assert.Contains(ReceiptLedger.Evaluate(input).Issues, issue => issue.Code == LedgerIssueCode.InvalidEconomicEvidence);

        var complete = input with { Fragments = [.. input.Fragments, description, quantity] };
        Assert.Equal(LedgerStatus.Reconciled, ReceiptLedger.Evaluate(complete).Status);

        var duplicate = complete with { Components = [purchase with { AdditionalEvidence = [description.Id, purchase.PrimarySourceFragmentId] }] };
        Assert.Contains(ReceiptLedger.Evaluate(duplicate).Issues, issue => issue.Code == LedgerIssueCode.InvalidEconomicEvidence);

        var summary = complete with { Fragments = [new(purchase.PrimarySourceFragmentId, LedgerFragmentKind.Payment), description, quantity] };
        Assert.Contains(ReceiptLedger.Evaluate(summary).Issues, issue => issue.Code == LedgerIssueCode.InvalidEconomicEvidence);
    }

    [Fact]
    public void Included_component_requires_a_counted_parent_in_the_same_snapshot_and_a_reason()
    {
        var purchase = Component("purchase", 8m);
        var discount = Component("included", -2m, LedgerComponentKind.Discount) with
        {
            Inclusion = LedgerInclusion.IncludedInOther, ParentComponentId = Guid.NewGuid(), Reason = "Net on line"
        };
        var foreign = ReceiptLedger.Evaluate(Input(8m, purchase, discount));
        Assert.Contains(foreign.Issues, issue => issue.Code == LedgerIssueCode.InvalidIncludedParent);
        Assert.False(foreign.CanConfirmWithException);

        var noReason = ReceiptLedger.Evaluate(Input(8m, purchase, discount with { ParentComponentId = purchase.Id, Reason = " " }));
        Assert.Contains(noReason.Issues, issue => issue.Code == LedgerIssueCode.InvalidIncludedParent);
    }

    [Fact]
    public void Missing_headers_and_unresolved_duplicates_block_exception_confirmation()
    {
        var input = Input(8m, Component("purchase", 8m));
        var result = ReceiptLedger.Evaluate(input with
        {
            DeclaredTotal = null, PurchaseDate = null, Currency = null, DuplicatePending = true
        });

        Assert.Equal(LedgerStatus.NeedsReview, result.Status);
        Assert.False(result.CanConfirmWithException);
        Assert.Equal(8m, result.ComputedDue);
        Assert.Equal(
            new[] { LedgerIssueCode.MissingDate, LedgerIssueCode.MissingCurrency, LedgerIssueCode.MissingTotal, LedgerIssueCode.DuplicateCandidate },
            result.Issues.Select(issue => issue.Code));

        var unsupported = ReceiptLedger.Evaluate(input with { Currency = "USD" });
        Assert.Contains(unsupported.Issues, issue => issue.Code == LedgerIssueCode.UnsupportedCurrency);
        Assert.False(unsupported.CanConfirmWithException);
    }

    [Fact]
    public void Nonfiscal_precision_invalid_sign_and_out_of_range_sum_are_rejected()
    {
        var result = ReceiptLedger.Evaluate(Input(8m, Component("purchase", 8.001m), Component("return", 1m, LedgerComponentKind.Return)));
        Assert.Equal(LedgerStatus.Invalid, result.Status);
        Assert.Equal(2, result.Issues.Count(issue => issue.Code == LedgerIssueCode.InvalidAmount));

        var outOfRange = ReceiptLedger.Evaluate(Input(8m, Component("a", 9_999_999_999_999_999.99m), Component("b", 0.01m)));
        Assert.Null(outOfRange.ComputedDue);
        Assert.Contains(outOfRange.Issues, issue => issue.Code == LedgerIssueCode.AmountOutOfRange);

        var overflowingInput = ReceiptLedger.Evaluate(Input(8m, Component("a", decimal.MaxValue), Component("b", decimal.MaxValue)));
        Assert.Null(overflowingInput.ComputedDue);
        Assert.Equal(2, overflowingInput.Issues.Count(issue => issue.Code == LedgerIssueCode.AmountOutOfRange));
    }

    private static LedgerComponent Component(string key, decimal? amount, LedgerComponentKind kind = LedgerComponentKind.Base, Guid? lineId = null)
        => new(Guid.NewGuid(), key, Guid.NewGuid(), kind, LedgerInclusion.Counted, amount, lineId);

    private static ReceiptLedgerInput Input(decimal? declared, params LedgerComponent[] components)
        => new(new DateOnly(2026, 11, 30), "EUR", declared,
            components.Select(component => component.PrimarySourceFragmentId).Distinct()
                .Select(id => new LedgerFragment(id, LedgerFragmentKind.Economic)).ToArray(),
            [], components, [], CoverageComplete: true, DuplicatePending: false, PaymentsComplete: false);
}
