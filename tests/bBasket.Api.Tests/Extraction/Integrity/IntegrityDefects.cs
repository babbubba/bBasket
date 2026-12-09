namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// Amount-integrity defects still open on dev (reviews 2026-12-07 and 2026-12-08, docs/reviews/20261208-GEO-consolidated-amount-integrity.md).
/// Every test that proves one of them asserts the CORRECT behaviour and is skipped with the reason below: whoever fixes the defect
/// removes the Skip of the cases it closes (one case per variant, so a variant still open stays visible). Never weaken the assertion
/// to make a case pass.
/// </summary>
internal static class IntegrityDefects
{
    public const string R1 = "GEO-INT R1 aperto: pagina non normalizzata inclinata ~3°, celle separate e interprete che cita l'importo " +
        "della riga vicina danno un Verified falso (A01 = 1,32, stampato 0,95).";
    public const string R2 = "GEO-INT R2 aperto: la riga letta nella sovrapposizione fra segmenti diventa due righe Verified con " +
        "l'importo contato due volte (dedup OverlapRatio >= 0,8 fallita con rumore di 3 px su pagina inclinata non normalizzata).";
    public const string R3 = "GEO-INT R3 aperto: il raffinatore promuove a Refined una colonna descrizioni disegnata 0,8-1,1 passo " +
        "fuori posto e con prezzi in celle separate ogni riga diventa Verified con l'importo della riga vicina.";
    public const string S1 = "GEO-INT S1 aperto: pagina inclinata >= 2,5°, colonne descrizioni e prezzi raffinate indipendentemente " +
        "danno Verified falsi (DESC k con il prezzo della riga k±1).";
    public const string S2 = "GEO-INT S2 aperto: due regioni Estimated adiacenti, una spostata di una riga, vengono raffinate " +
        "(Refined) sulle righe stampate sbagliate e due righe reclamano la stessa riga stampata.";
    public const string S3 = "GEO-INT S3 aperto: una regione o i riquadri cloud spostati di 0,8-1,1 passo vengono raffinati " +
        "(Refined) sulla riga stampata vicina.";
    public const string W1 = "GEO-INT W1 aperto: ricevuta lunga normalizzata e dritta, l'ultimo segmento contiene solo il piè di " +
        "pagina e l'assembler lo marca ManualReviewRequired/incompleto: NeedsReview su una ricevuta corretta (fail-closed).";
    public const string F2b = "GEO-INT F2b aperto: ReceiptBoxRefiner.Refine impiega più di 10 s, CPU illimitata, su un riquadro di " +
        "altezza 10^6 (oggi non raggiungibile dal provider, va limitato).";
}
