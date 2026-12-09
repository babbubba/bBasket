# Handoff GEO-G5 / righe fisiche sul normalizzato / subagent geo-normalize

- Timestamp UTC: 2026-12-07T13:00Z
- Parent session ID / task packet path: coordinator session 7dffc30a (messaggio inline G5; contratto A in [GEO-UX-CONTRACTS](../execution/GEO-UX-CONTRACTS.md), contratto C §4.1)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-G5-rows-normalized.md`, committato su `feature/geo-rows-normalized` nel worktree `.claude/worktrees/agent-accd0b4860a666bb8`
- Active lock paths / claimed UTC: nessuno per G5. Sullo stesso branch segue G4c (commit separati, handoff proprio).
- Autore/role (coordinator/subagent): subagent geo-normalize
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested not stated / actual claude-opus-5-5, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-rows-normalized` dal `dev` locale 92f774e; commit 8182497 (codice), 878a747 (test), più ADR e questo handoff. Nessun push, nessun merge.
- Assigned task, R IDs, gate, owner: GEO-G5; owner geo-normalize
- Stato proposto: REVIEW
- Handoff precedenti consultati: [G4](20261207-GEO-G4-normalize.md), [G4b](20261207-GEO-G4b-normalized-box.md), [G1/G2](20261207-GEO-G1-G2-rows.md)
- Spec/ADR e versione consultate: ADR-37 (punto 6 persistenza, aggiornato), GEO-UX-CONTRACTS

## Scope e risultato
Obiettivo: quando la geometria della pagina è `Applied`, eseguire il rilevatore del contratto A (`ReceiptRowDetector.Detect`, `rows-v1`, riusato così com'è) sull'immagine normalizzata e salvare le righe fisiche con la geometria, in coordinate unitarie del normalizzato. Non-scope: esposizione API (non serve alla UI ora), modifiche ai gate di integrità G1, frontend, client generato, chiamate AI.

| Criterio | Esito | Prova |
|---|---|---|
| Righe rilevate sul normalizzato e salvate (quad/righe unitarie + versione rilevatore), additivo e nullable | PASS | `NormalizedPageRows`, `ReceiptPageNormalizer.DetectRows`; colonne `row_detector_version`/`rows_json` già presenti da G4, nessuna migrazione; test di flusso Postgres |
| Versioning: niente `geometry-v2` | PASS | la forma della geometria non cambia; le righe hanno la propria versione `rows-v1` in `row_detector_version`. Ricevute vecchie intatte (righe null) |
| Una sola rilevazione per pagina dove conveniente; percorso non normalizzato identico | PASS (con motivazione) | vedi Decisioni |
| Nessuna esposizione API | PASS | nessun file API toccato |
| Misura offline sui due campioni privati | PASS | tabella sotto, solo numeri |
| Gate G1 non allentati | PASS | `ReceiptRowDetector` non modificato |

## Modifiche
- `src/backend/bBasket.Infrastructure/Imaging/NormalizedPageRows.cs` (nuovo): record `NormalizedPageRows(Version, Width, Height, Pitch, AngleDegrees, Rows, Gaps)`, `NormalizedPageRow`, `NormalizedRowGap`. `Detect(byte[] jpeg)` decodifica con SkiaSharp il JPEG normalizzato memorizzato (la stessa immagine che vedono trascrittore e UI) e chiama il rilevatore; `From(model, w, h)` converte in coordinate unitarie (x/larghezza, y/altezza, clamp [0,1], 6 decimali). La riga è la banda [Top, Bottom] al centro orizzontale, inclinata di AngleDegrees; quad = (L, T−d), (R, T+d), (R, B+d), (L, B−d) con d = tan(angolo)·(R−L)/2.
- `Imaging/ReceiptPageNormalizer.cs`: nel ramo `Applied` codifica il JPEG una volta, rileva le righe, imposta `RowDetectorVersion`/`RowsJson` (JSON web) e poi salva lo stesso buffer. `DetectRows` intercetta ogni eccezione tranne OOM: warning con solo il tipo, righe null, la geometria resta valida. Log con numero di righe e ms.
- `Imaging/ReceiptPageGeometryRecord.cs`, `Imaging/PageGeometry.cs`: solo commenti.
- `docs/adr/DECISIONS.md` ADR-37 punto 6: regola G5.

Decisioni:
- **Nessun riuso della rilevazione nel tiling/raffinamento.** `ReceiptTileCuts.Place` rileva su ciascun segmento dentro `ReceiptTranscription.ReadAsync`, raggiungibile solo tramite `IReceiptExtractor`/`AiInput`. `ReceiptBoxRefiner` rileva per regione di gruppo sull'immagine del tile, con contesto di 3 passi e statistiche dipendenti dalla regione. Condividere la rilevazione di pagina cambierebbe i risultati (passo/soglie per regione) oppure richiederebbe di passare il modello nelle firme di estrazione, con rischio di divergenza sul percorso non normalizzato. Costo evitato basso: la rilevazione di pagina costa 130–215 ms una sola volta per pagina (cache nella riga di geometria). Riuso rimandato a un task esplicito se servirà alla UI o al refiner.
- Nessun backfill per le pagine normalizzate prima di G5: nessuna in deploy.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter "FullyQualifiedName~ReceiptNormalizationFlowTests\|FullyQualifiedName~NormalizedPageRowsTests"` con `BBASKET_TEST_POSTGRES` | .NET 10, PostgreSQL 18 locale | 0 | 6/6 superati | flusso Applied: versione `rows-v1`, righe da jsonb uguali a una nuova rilevazione sul normalizzato memorizzato, ≥60 righe, righe sicure entro ±0,5°; flusso non Applied: righe null |
| `NormalizedPageRowsTests.Private_samples_rows_on_derivative_and_normalized_page` con `BBASKET_GEOMETRY_SAMPLES` | campioni privati, sola lettura, solo numeri | 0 | misura | tabella sotto |
| Suite completa `dotnet test src/backend/bBasket.sln` con `BBASKET_TEST_POSTGRES`, alla fine di G4c (stesso branch) | .NET 10, PostgreSQL 18 locale | 0 | 1342/1342 superati | [handoff G4c](20261207-GEO-G4c-review-fixes.md) |

Sintetico (foglio inclinato lungo): 77 righe rilevate contro 76 stampate nell'inquadratura, passo 24 px, tutte le righe stampate dentro una riga rilevata.

Campioni privati (rilevatore invariato, derivato contro normalizzato):

| Campione | Derivato: righe / conf. 0 / angoli sicuri (p10..p90) / ms | Normalizzato: righe / conf. 0 / angoli sicuri (p10..p90) / ms | Regione curva (conf. 0 sul derivato) sul normalizzato |
|---|---|---|---|
| 0 (lungo, cedolino di pagamento curvo) | 77 / 24 (y 1172..1919 px) / −1,58..2,63° (−1,29..2,44) / 210 | 82 / 0 / −0,93..1,68° (−0,44..1,03) / 127 | 31 righe, **31 con confidenza > 0**, angoli −0,09..1,68° |
| 1 (T) | 37 / 5 (y 1574..1814) / −2,40..1,71° (−0,97..1,69) / 229 | 40 / 0 / −1,58..0,71° (−1,11..0,71) / 215 | 5 righe, **5 con confidenza > 0**, angoli −0,10..0,46° |

Lettura onesta: sul normalizzato nessuna riga resta a confidenza 0 e la dispersione degli angoli si dimezza circa. La curvatura residua del cedolino arriva comunque a 1,68° (entro ±3°, non zero): la normalizzazione è un'omografia e non srotola la carta curva. Non è verificato che più righe diventino `Refined` nell'estrazione: servirebbe una nuova trascrizione live, esclusa (nessuna chiamata AI).

## Blocchi/rischi
- Nessun blocco. Il costo aggiuntivo è 130–215 ms di CPU per pagina `Applied`, una volta sola.
- `rows_json` è jsonb: Postgres riordina le chiavi, quindi i consumer devono deserializzare e non confrontare il testo.
- Le righe del normalizzato non sono ancora usate dall'estrazione. Un consumer futuro (UI o refiner) deve controllare `row_detector_version`.

## Ripresa
Prossimo passo: G4c sullo stesso branch (fix della review di sicurezza/integrità). Da non rifare: la misura sui campioni, già registrata. Checklist: diff rivisto, test registrati, segreti e dati reali esclusi, handoff persistito; il coordinatore aggiorna board e LATEST.
