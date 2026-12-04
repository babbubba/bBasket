using bBasket.Domain.Pricing;

namespace bBasket.Infrastructure.Persistence;

public sealed class Receipt : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? PublishedRevisionId { get; set; }
    public Guid? WorkingDraftId { get; set; }
    public ReceiptStatus Status { get; set; }
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ReceiptDraft : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid? BasePublishedRevisionId { get; set; }
    public Guid? PreviousWorkingDraftId { get; set; }
    public ReceiptDraftStatus Status { get; set; }
    public long Version { get; set; } = 1;
    public Guid? StoreId { get; set; }
    public string? MerchantName { get; set; }
    public string? MerchantAddress { get; set; }
    public string? MerchantVatNumber { get; set; }
    public string? ReceiptNumber { get; set; }
    public DateOnly? PurchaseDate { get; set; }
    public TimeOnly? PurchaseTime { get; set; }
    public string? TimeZone { get; set; }
    public string? Currency { get; set; }
    public decimal? DeclaredTotal { get; set; }
    public string? FiscalFingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReceiptRevision : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid? PreviousRevisionId { get; set; }
    public Guid? PublishedFromDraftId { get; set; }
    public int RevisionNumber { get; set; }
    public Guid PublishedByUserId { get; set; }
    public DateTimeOffset PublishedAt { get; set; }
    public string? Reason { get; set; }
    public ReconciliationStatus ReconciliationStatus { get; set; }
    public Guid? StoreId { get; set; }
    public string? MerchantName { get; set; }
    public string? MerchantAddress { get; set; }
    public string? MerchantVatNumber { get; set; }
    public string? ReceiptNumber { get; set; }
    public DateOnly PurchaseDate { get; set; }
    public TimeOnly? PurchaseTime { get; set; }
    public string? TimeZone { get; set; }
    public required string Currency { get; set; }
    public decimal DeclaredTotal { get; set; }
    public decimal ComputedDue { get; set; }
    public string? FiscalFingerprint { get; set; }
    /// <summary>
    /// <see cref="bBasket.Domain.Catalog.PrintedMerchantKey"/> of the printed merchant name and address, computed when the revision is
    /// inserted (null: no printed name). Immutable like the revision; only a backfill of a newer key version rewrites it.
    /// </summary>
    public string? PrintedMerchantKey { get; set; }
    /// <summary>Version of the rule that computed <see cref="PrintedMerchantKey"/> (null: not computed yet, see the backfill).</summary>
    public string? PrintedMerchantKeyVersion { get; set; }
    /// <summary>
    /// Opaque client-facing handle of <see cref="PrintedMerchantKey"/> (<see cref="bBasket.Domain.Catalog.PrintedMerchantKey.Handle"/>,
    /// scoped by workspace; null when the key is null). Written with the key, never alone.
    /// </summary>
    public string? PrintedMerchantHandle { get; set; }

    /// <summary>Computes the printed merchant key of the current rule and its handle (called once, when the revision is inserted).</summary>
    public void StampPrintedMerchantKey()
    {
        PrintedMerchantKey = bBasket.Domain.Catalog.PrintedMerchantKey.Of(MerchantName, MerchantAddress);
        PrintedMerchantKeyVersion = bBasket.Domain.Catalog.PrintedMerchantKey.Version;
        PrintedMerchantHandle = bBasket.Domain.Catalog.PrintedMerchantKey.Handle(WorkspaceId, PrintedMerchantKey);
    }
}

public sealed class ReceiptLineIdentity : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ReceiptLineVersion : IReceiptSnapshotChild
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid? DraftId { get; private set; }
    public Guid? RevisionId { get; private set; }
    public Guid LineIdentityId { get; set; }
    public int Sequence { get; set; }
    public string? RawText { get; set; }
    public string? ManualDescription { get; set; }
    public Guid? ManualSourceFragmentId { get; set; }
    public decimal? ManualUnitPrice { get; set; }
    public decimal? ManualLineAmount { get; set; }
    public ReceiptLineKind Kind { get; set; }
    public string? PrintedCode { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? FormatId { get; set; }
    /// <summary>Private proposal this line stands for (same-workspace foreign key); set by the owner, never shared.</summary>
    public Guid? ProposalId { get; set; }
    public decimal? Quantity { get; set; }
    public string? SaleUnit { get; set; }
    public decimal? PrintedUnitPrice { get; set; }
    public decimal? ComputedUnitPrice { get; set; }
    public decimal? PrintedAmount { get; set; }
    public decimal? NetAmount { get; set; }
    public decimal? VatRate { get; set; }
    public ValueOrigin QuantitySource { get; set; }
    public ValueOrigin UnitPriceSource { get; set; }
    public decimal? FormatNetQuantity { get; set; }
    public string? FormatNetUnit { get; set; }
    public ValueOrigin ResolutionSource { get; set; }
    /// <summary>
    /// ADR-36: how far the amount is known to belong to this line. Set from the extraction, Manual when the owner changes the
    /// amount, Attested when the owner confirms an unverified one; copied unchanged into every later snapshot. Rows saved before
    /// EV stay NotAssessed (decision D4).
    /// </summary>
    public LineAmountAssociation AmountAssociation { get; set; }
}

public sealed class ReceiptLineLineage : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid OldLineIdentityId { get; set; }
    public Guid NewLineIdentityId { get; set; }
    public LineageRelation Relation { get; set; }
    public required string Reason { get; set; }
}

public sealed class RawPrintedFragment : IReceiptSnapshotChild
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid? DraftId { get; private set; }
    public Guid? RevisionId { get; private set; }
    public FragmentOrigin Origin { get; set; }
    public int? PageIndex { get; set; }
    public int? SegmentIndex { get; set; }
    public int Sequence { get; set; }
    public string? RawText { get; set; }
    public FragmentKind Kind { get; set; }
}

public sealed class ReceiptEconomicComponent : IReceiptSnapshotChild
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid? DraftId { get; private set; }
    public Guid? RevisionId { get; private set; }
    public Guid PrimarySourceFragmentId { get; set; }
    public int? SourceAllocation { get; set; }
    public Guid? LineVersionId { get; set; }
    public required string EventKey { get; set; }
    public EconomicComponentKind Kind { get; set; }
    public decimal? SignedAmount { get; set; }
    public EconomicInclusion Inclusion { get; set; }
    public Guid? ParentComponentId { get; set; }
    public EconomicInclusion RequiredParentInclusion { get; private set; }
    public DiscountAttribution Attribution { get; set; }
    public string? Reason { get; set; }
}

public sealed class EconomicEvidence : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid ComponentId { get; set; }
    public int Sequence { get; set; }
    public Guid FragmentId { get; set; }
}

public sealed class ReceiptPayment : IReceiptSnapshotChild
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid? DraftId { get; private set; }
    public Guid? RevisionId { get; private set; }
    public PaymentKind Kind { get; set; }
    public decimal AppliedAmount { get; set; }
    public decimal? Tendered { get; set; }
    public decimal? Change { get; set; }
}

public interface IReceiptSnapshotChild : IWorkspaceOwned
{
    Guid ReceiptId { get; }
    Guid? DraftId { get; }
    Guid? RevisionId { get; }
    Guid SnapshotId { get; }
    bool IsPublished { get; }
}

public enum ReceiptStatus { Unpublished, Active, Voided }
public enum ReceiptDraftStatus { Draft, Processing, NeedsReview, Failed, Cancelled, Published, Superseded }
public enum ReconciliationStatus { Reconciled, Discrepancy }
public enum ReceiptLineKind { Unknown, Product, Service, Deposit, Return }
public enum ValueOrigin { Unknown, Printed, Derived, Manual, AiProposal, VerifiedAlias }
public enum LineageRelation { Split, Merge, Replacement }
public enum FragmentOrigin { Printed, Manual }
public enum FragmentKind { Unknown, Product, Service, Deposit, Return, Discount, Rounding, Payment, Informational }
public enum EconomicComponentKind { Unknown, Base, Discount, Return, Deposit, Service, Rounding }
public enum EconomicInclusion { Unknown, Counted, IncludedInOther }
public enum DiscountAttribution { Unknown, General, Personal }
public enum PaymentKind { Unknown, Cash, Card, Voucher, Other }
