namespace bBasket.Domain.Receipts;

// Each collection must be loaded from the same receipt snapshot by the caller.
public sealed record ReceiptLedgerInput(
    DateOnly? PurchaseDate,
    string? Currency,
    decimal? DeclaredTotal,
    IReadOnlyList<LedgerFragment> Fragments,
    IReadOnlyList<LedgerLine> Lines,
    IReadOnlyList<LedgerComponent> Components,
    IReadOnlyList<LedgerPayment> Payments,
    bool CoverageComplete,
    bool DuplicatePending,
    bool PaymentsComplete);

public sealed record LedgerFragment(Guid Id, LedgerFragmentKind Kind, decimal? AllocationTotal = null);

public sealed record LedgerLine(Guid Id, LedgerLineKind Kind, decimal? Quantity, decimal? UnitPrice, decimal? FiscalAmount);

public sealed record LedgerComponent(
    Guid Id,
    string EventKey,
    Guid PrimarySourceFragmentId,
    LedgerComponentKind Kind,
    LedgerInclusion Inclusion,
    decimal? SignedAmount,
    Guid? LineVersionId = null,
    Guid? ParentComponentId = null,
    string? Reason = null,
    IReadOnlyList<Guid>? AdditionalEvidence = null,
    int? SourceAllocation = null);

public sealed record LedgerPayment(decimal? AppliedAmount, decimal? Tendered = null, decimal? Change = null, Guid? Id = null);

public enum LedgerFragmentKind { Unknown, Economic, Payment, Informational }
public enum LedgerLineKind { Unknown, Product, Service, Deposit, Return }
public enum LedgerComponentKind { Unknown, Base, Discount, Return, Deposit, Service, Rounding }
public enum LedgerInclusion { Unknown, Counted, IncludedInOther }

public enum LedgerStatus { Reconciled, NeedsReview, Invalid }
public enum LedgerIssueSeverity { Warning, Review, Required, Invalid }

public enum LedgerIssueCode
{
    MissingDate,
    MissingCurrency,
    UnsupportedCurrency,
    MissingTotal,
    DuplicateCandidate,
    IncompleteCoverage,
    MissingEconomicComponent,
    MissingLineAmount,
    UnknownEconomicKind,
    UnknownInclusion,
    InvalidComponent,
    DuplicateCanonicalEvent,
    DuplicateEconomicSource,
    InvalidEconomicEvidence,
    InvalidSourceAllocation,
    InvalidIncludedParent,
    InvalidLineReference,
    InvalidQuantity,
    InvalidAmount,
    AmountOutOfRange,
    QuantityPriceMismatch,
    LineAmountMismatch,
    TotalMismatch,
    IncompletePayments,
    PaymentMismatch
}

public sealed record LedgerIssue(
    LedgerIssueCode Code,
    LedgerIssueSeverity Severity,
    Guid? EntityId = null,
    decimal? ExpectedAmount = null,
    decimal? ActualAmount = null);

public sealed record LedgerLineAmounts(decimal? CalculatedExtension, decimal? NetAmount);

public sealed record ReceiptLedgerResult(
    LedgerStatus Status,
    decimal? ComputedDue,
    decimal? DeclaredTotalDifference,
    decimal? AppliedPaymentTotal,
    IReadOnlyDictionary<Guid, LedgerLineAmounts> LineAmounts,
    IReadOnlyList<LedgerIssue> Issues)
{
    public bool CanConfirmNormally => Status == LedgerStatus.Reconciled;

    // The publication workflow must still check the actor's exception grant and require a reason.
    public bool CanConfirmWithException => Status == LedgerStatus.NeedsReview && ComputedDue.HasValue &&
        Issues.All(issue => issue.Severity is LedgerIssueSeverity.Review or LedgerIssueSeverity.Warning);
}
