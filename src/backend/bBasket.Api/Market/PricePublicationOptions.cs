namespace bBasket.Api.Market;

/// <summary>
/// Deploy-only switch of the shared price publication (ADR-36 addendum of 2026-12-09, temporary until R1, R2 and R3 of the
/// 2026-12-08 amount-integrity review are closed). Never editable from the admin panel or any API: it is read from the host
/// configuration (environment <c>PricePublication__TrustExtractedAmounts</c>, compose variable
/// <c>BBASKET_PRICE_TRUST_EXTRACTED_AMOUNTS</c>). After a change, <c>--backfill-prices</c> (or <c>--migrate</c>) applies it to the
/// sources that already exist (runbook operations).
/// </summary>
public sealed class PricePublicationOptions
{
    public const string SectionName = "PricePublication";

    /// <summary>
    /// False (default, fail closed): only amounts entered or attested by the owner (Manual, Attested) reach the shared market;
    /// extracted (Verified) and history (NotAssessed) amounts stay private until the owner attests them line by line. True: the
    /// eligibility-v2 behavior, where a Verified or NotAssessed amount is published without the owner's word.
    /// </summary>
    public bool TrustExtractedAmounts { get; set; }
}
