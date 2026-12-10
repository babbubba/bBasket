namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// Amount-integrity defects still open on dev (reviews 2026-12-07 and 2026-12-08, docs/reviews/20261208-GEO-consolidated-amount-integrity.md).
/// Every test that proves one of them asserts the CORRECT behaviour and is skipped with the reason below: whoever fixes the defect
/// removes the Skip of the cases it closes (one case per variant, so a variant still open stays visible). Never weaken the assertion
/// to make a case pass. R1, R2, R3, S1, S2, S3 and F2b were closed by GEO-INT PA/PB (overlap identity, refine-v2 veto, tilt limit
/// on Detected boxes, F2b bounds): their cases run without Skip.
/// </summary>
internal static class IntegrityDefects
{
    public const string W1 = "GEO-INT W1 aperto: ricevuta lunga normalizzata e dritta, l'ultimo segmento contiene solo il piè di " +
        "pagina e l'assembler lo marca ManualReviewRequired/incompleto: NeedsReview su una ricevuta corretta (fail-closed).";
}
