# GEO-UX — contratti condivisi e ricalibrazione delle stime

Stato: **APPROVATO** dal committente il 2026-12-07 ([piano](GEO-UX-PLAN.md)). Contratti congelati dal coordinatore prima dell'avvio dei subagenti: un cambiamento passa dal coordinatore, non da un subagente all'altro.

## 1. Decisioni approvate

- OpenCvSharp4 slim, con ADR-37.
- Preprocessing automatico e locale: deskew, crop conservativo e prospettiva (A), più righe fisiche (B). Il dewarp (C/G6) è rinviato.
- Sconti, note e dettagli quantità collegati all'articolo solo come evidenza visiva. La semantica del ledger non cambia.
- UX:
  - ordine dello scontrino con filtro «Da verificare»;
  - conferma in un popover su desktop e in un bottom sheet su smartphone;
  - sidebar chiusa automaticamente in revisione, con il suo stato ripristinato all'uscita;
  - compatto predefinito su desktop;
  - splitter ridimensionabile, scroll indipendenti e preferenze ricordate.
- Integrità prima del target: un riquadro incerto resta `Estimated`. Il 95% di `Refined` è un obiettivo, non una soglia da forzare.

## 2. Contratto A — righe fisiche (unico rilevatore per G1, G2 e G5)

Il rilevamento delle righe stampate si implementa **una volta sola**, in G1, in codice gestito senza OpenCV, su pixel già decodificati da SkiaSharp. Lo spike GEO-B mostra che separare le righe sugli spazi vuoti funziona anche senza raddrizzare. Gli altri task lo riusano:

| Task | Uso del rilevatore |
|---|---|
| G1 | allineare le righe lette alle bande dentro una regione stimata |
| G2 | tagliare i tile nello spazio bianco fra due righe |
| G5 | eseguire lo stesso rilevatore sull'immagine normalizzata di G4 e salvare le righe nella `PageGeometry` |

OpenCV serve solo a G4: maschera della carta, bordi, omografia e deskew.

Namespace `bBasket.Infrastructure.Imaging`, firme vincolanti (i dettagli interni sono liberi):

```csharp
/// Luminanza 8 bit, riga per riga. Creata una volta da un SKBitmap già decodificato; mai da byte caricati.
public sealed class GrayImage { public int Width { get; } public int Height { get; } public ReadOnlyMemory<byte> Pixels { get; } }

public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// Una riga stampata nello spazio pixel dell'immagine analizzata. Top/Bottom misurati al centro orizzontale della riga,
/// AngleDegrees è la pendenza locale (positiva = scende verso destra). AmountColumnInk: c'è inchiostro nel quinto destro.
public sealed record PrintedRow(int Index, double Top, double Bottom, double Left, double Right, double AngleDegrees,
    double Confidence, bool AmountColumnInk);

/// Spazio bianco fra due righe consecutive, utile per tagliare i tile (G2).
public readonly record struct RowGap(double Top, double Bottom, int AboveRow);

public sealed record PrintedRowModel(string Version, IReadOnlyList<PrintedRow> Rows, IReadOnlyList<RowGap> Gaps,
    double Pitch, double AngleDegrees);

public static class ReceiptRowDetector
{
    public const string Version = "rows-v1";
    public static PrintedRowModel Detect(GrayImage image, PixelRect? region = null);
}
```

Regole:
- deterministico;
- nessuna soglia fissa assoluta: ricavate dall'immagine (Otsu o percentili);
- angolo locale stimato per fascia entro ±3°;
- QR e loghi esclusi (bande troppo alte o con densità anomala);
- un cambio di comportamento incrementa `Version`.

## 3. Contratto B — collegamento visivo degli sconti (G3 → UX)

Nuovo campo facoltativo della review di estrazione, accanto a `lineAnnotations`, che non cambia:

```ts
review.lineLinks?: Array<{
  lineIdentityId: string;              // l'articolo
  linkedLineIdentityId: string | null; // la riga di bozza collegata (es. lo sconto), null se è solo testo stampato
  fragmentIds: string[];               // frammenti stampati del collegamento
  kind: 'Discount' | 'QuantityDetail';
}>
```

C#: `ReceiptExtractionLineLink(Guid LineIdentityId, Guid? LinkedLineIdentityId, IReadOnlyList<Guid> FragmentIds, string Kind)`.

- Emesso **solo** quando il collegamento è affidabile per una regola deterministica documentata, per esempio: sconto stampato subito dopo l'articolo, senza altri articoli in mezzo, e importo coerente. Nei casi ambigui non si emette nulla.
- Non tocca `ReceiptReferenceAssembler` per gli importi, il ledger né le anomalie.
- La UI lo legge in modo tollerante, come `boxQuality`: assente significa nessun collegamento.
- **Precisazione dopo G3 (`links-v1`):**
  - `linkedLineIdentityId` oggi è sempre `null`, perché gli sconti sono componenti del ledger e non righe di bozza;
  - la UI evidenzia i `fragmentIds` del collegamento insieme all'articolo, e un clic su uno di questi frammenti seleziona `lineIdentityId`;
  - `kind` in OpenAPI è una stringa semplice.

## 4. Contratto C — geometria di pagina e spazi di coordinate (G4/G5 → UX)

- **Originale e derivato attuale immutati.** Il normalizzato è un nuovo derivato, salvato solo se tutti i controlli di qualità passano.
- **`PageGeometry` per pagina, versionata** (`geometry-v1`):
  - stato `Applied` / `Skipped` / `Rejected`, con motivo;
  - matrice 3×3 derivato → normalizzato e inversa;
  - dimensioni;
  - metriche;
  - in G5, le righe fisiche;
  - versione del rilevatore.
- **Spazio delle evidenze.** Ogni evidenza resta un rettangolo nello spazio dell'immagine effettivamente trascritta.
  - Nella vista l'esposizione è facoltativa: `segments[].geometry.coordinateSpace: 'Derivative' | 'Normalized'` e `segments[].geometry.geometryVersion`.
  - Se mancano, vale `Derivative`: stesso significato di oggi per tutti gli scontrini già elaborati, senza migrazioni distruttive né rielaborazioni.
- **Immagini.** `ReceiptImageView` acquisisce un facoltativo `normalized?: { href: string; geometryVersion: string; toDerivative: number[] /* 3×3 riga per riga */ ; width: number; height: number }`. È presente solo se la geometria è `Applied`.
- **UI:**
  - con `normalized` presente mostra il normalizzato per default e i rettangoli direttamente;
  - un toggle porta all'originale, disegnando i quadrilateri trasformati con `toDerivative`;
  - un riquadro in spazio `Derivative` sul normalizzato non si disegna mai senza trasformarlo.
- La forma finale del DTO la decide G4 e la pubblica nel proprio handoff. Il coordinatore la congela prima che la UX implementi il toggle.

## 5. Versioni da incrementare

| Modifica | Versione |
|---|---|
| Rilevatore | `rows-v1` |
| Allineamento del raffinatore (G1) | nuovo valore di `ReceiptSpatialRules.Version` (`spatial-v3`), perché cambia l'affidabilità dei `Refined` |
| Taglio dei tile e unione per sequenza (G2) | nuovo identificatore registrato nella diagnostica di tiling |
| Geometria di pagina (G4) | `geometry-v1` |

## 6. Ownership dei file (un solo writer per file)

| Agente | Task | File di proprietà | Branch |
|---|---|---|---|
| geo-rows | G1 → G2 | `Imaging/ReceiptRowDetector.cs` e tipi del contratto A, `Extraction/ReceiptBoxRefiner.cs`, `ReceiptLayoutReader.cs`, `ReceiptExtractionBudget.cs`, `ReceiptExtractionTiles.cs`, `ReceiptSpatialRules.cs` (solo la versione); i relativi test | `feature/geo-rows` |
| geo-links | G3 | parte evidenza di `ReceiptReferenceAssembler.cs`, `ReceiptExtractionMapper.cs`, `ReceiptExtractionTypes.cs`, endpoint di estrazione; i relativi test | `feature/geo-links` |
| geo-normalize | G4 (poi G5) | nuovo `Imaging/*` tranne il contratto A, `Storage/*`, migrazione, `ReceiptExtractorStage.cs` (un solo punto di aggancio prima del tiling), ADR-37, Dockerfile/pacchetti | `feature/geo-normalize` |
| geo-capture | G0 | `receipts/receipt-capture.*`, documentazione dell'upload | `feature/geo-capture` (solo se cambia codice) |
| review-ux | U1 + UXC | `receipts/receipt-detail.*`, `receipt-evidence.*`, `receipts.css`, nuovi `receipt-lines.*` e `review-splitter.ts`, eventuale stato della sidebar nella shell | `feature/geo-review-ux` |

- `types.gen.ts` (client generato) non si modifica a mano. Il coordinatore lo rigenera all'integrazione; prima di allora la UX legge i nuovi campi in modo tollerante.
- TASKBOARD e LATEST li scrive solo il coordinatore. Ogni subagente scrive il proprio handoff `docs/handoffs/20261207-GEO-<task>.md`.

## 7. Ricalibrazione delle stime

Il piano precedente sommava ore di effort a granularità grossolana. In particolare non contava il riuso:
- per la UX, componenti, API, logica di attestazione e conferma, `lineSources`/`selection` e un mockup già pronto. Il lavoro è soprattutto ristrutturare template e CSS;
- per il preprocessing, un solo rilevatore di righe condiviso fra G1, G2 e G5, quindi G5 si riduce al cablaggio e alla persistenza.

Le ore sono intervalli, non impegni.

| Task | Sviluppo convenzionale (persona esperta, senza AI) | Effort AI-assistito (agente + verifica coordinatore) | Note |
|---|---|---|---|
| G0 | 2–4 h | 0,5–1 h | analisi, eventuale ritocco di `receipt-capture` |
| G1 | 16–22 h | 4–6 h | rilevatore + allineamento DP + fixture sintetiche |
| G2 | 10–14 h | 2,5–4 h | riusa il rilevatore |
| G3 | 6–8 h | 1,5–2,5 h | regola deterministica + DTO |
| G4 | 22–30 h | 6–9 h | ADR, OpenCvSharp, derivato, migrazione, controlli di qualità |
| G5 | 6–10 h | 1,5–3 h | prima 10–16 h: ridotta dal rilevatore condiviso |
| U1 | 4–6 h | 1–1,5 h | |
| UXC-1…9 | 36–50 h | 9–14 h | prima 38–52 h di effort: ridotta dal riuso |
| Toggle normalizzato/originale (UX) | 4–6 h | 1–2 h | dopo G4 |
| Review indipendenti | 6–8 h | 2–3 h | rischio sui `Refined`, sicurezza nativa, UX/a11y |
| Integrazione, client, deploy, browser, rapporto | 6–8 h | 2–3 h | |
| **Totale** | **118–166 h** | **31–49 h** | |

**Tempo trascorso** (wall-clock, con 5 agenti in parallelo):

- **Percorso critico:** G1 → G2 → G5 (dopo G4) → review → integrazione → deploy → verifica nel browser. Effort sul percorso 13–20 h.
- **Tempo reale stimato:** **5–9 h**. Su OR12 il rapporto fra effort stimato e trascorso è stato circa 0,35–0,4.
- **Traccia UX:** 11–17 h di effort, con un solo writer per i file condivisi, quindi 4–7 h reali in parallelo. Non allunga il percorso critico, salvo il toggle che dipende da G4.

Il consuntivo per agente (durata, token se esposti, modello ed effort) va nella TASKBOARD e nel rapporto finale.
