# Handoff GEO-G4c / correzioni della review di sicurezza e integrità G4/G4b / subagent geo-normalize

- Timestamp UTC: 2026-12-07T15:30Z
- Parent session ID / task packet path: coordinator session 7dffc30a (messaggio inline G4c; review [20261207-GEO-G4-security-review](../reviews/20261207-GEO-G4-security-review.md), letta da `dev` 340daff)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-GEO-G4c-review-fixes.md`, committato su `feature/geo-rows-normalized` nel worktree `.claude/worktrees/agent-accd0b4860a666bb8`
- Active lock paths / claimed UTC: nessuno. I file ripresi da geo-rows (`ReceiptBoxRefiner`, `ReceiptLayoutReader`, `ReceiptExtractionBudget`, `ReceiptExtractionTiles`/`ReceiptTileCuts`, `ReceiptRowDetector` e tipi del contratto A) sono **identici a 92f774e** su questo branch (verificato con `git diff 92f774e -- <file>` vuoto).
- Autore/role (coordinator/subagent): subagent geo-normalize
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: requested not stated / actual claude-opus-5-5, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/geo-rows-normalized`, G5 fino a 3dbc6a3, G4c da 684b72e a 7e6a858 più questo handoff. Nessun push, nessun merge.
- Assigned task, R IDs, gate, owner: GEO-G4c (M1, M2, L1–L9 della review); owner geo-normalize
- Stato proposto: REVIEW
- Handoff precedenti consultati: [G4](20261207-GEO-G4-normalize.md), [G4b](20261207-GEO-G4b-normalized-box.md), [G5](20261207-GEO-G5-rows-normalized.md)
- Spec/ADR e versione consultate: ADR-37 (aggiornato: punti 1, 2, 3, 4, 6, 8, 9 e nuovi 10, 11, 12), runbook operations §7 e nuovo §12

## Scope e risultato
| Rilievo | Esito | Correzione | Prova |
|---|---|---|---|
| M1 spazio della pagina per job | PASS | `processing.jobs.page_space_json` (migrazione additiva `20261207081126_GeoPageSpacePin`, colonna jsonb nullable); `PageSpacePin` per pagina (derivato, oppure normalizzato con versione e hash), fissato una volta con `ProcessingJobStore.PinPageSpaceAsync` (vince il primo), riusato da ogni tentativo tramite `ReceiptPageNormalizer.ResolvePinnedAsync`, che ignora interruttore e analizzatore. Job con checkpoint ma senza pin (pre-G4c) = tutto derivato | `Transient_normalizer_failure_keeps_the_job_on_the_derivative_across_attempts` (analizzatore che fallisce al tentativo 1, errore AI transitorio sul segmento 1: tentativo 2 riusa il checkpoint del segmento 0, nessun `CheckpointMismatch`, nessuna nuova analisi); `Pinned_normalized_page_survives_a_retry_and_a_disabled_switch`. Prova a mutazione: togliendo il pin il primo test fallisce sulla geometria del segmento 1 |
| M2 costo dei segmenti | PASS | Lato estrazione, senza toccare tiling e budget condivisi: piano dei segmenti della pagina normalizzata nello stage sulla larghezza del derivato; `HarnessReceiptExtractor.TranscriptionFor` allarga `MaxAspect` di larghezza derivato / larghezza immagine (per eccesso), quindi bande e tagli usano il limite del derivato; `IReceiptExtractor.ExtractAsync` riceve `planningWidth`; se il piano normalizzato costa comunque di più si legge il derivato (`NoCostlier`). ADR-37 §10 | `NormalizedPlanCostTests`: forme dei campioni e altre 2, normalizzato ≤ derivato per segmenti e chiamate; tile 2 invece di 4 e mai oltre quanto riservato dal budget; campioni privati: L da (3 segmenti, 8 chiamate) a (1, 3), T da (2, 5) a (1, 3), uguali al derivato |
| L1 angolo e duplicati | PASS | bordi oltre 15° dalla verticale → `Skipped`/`edge_angle`; duplicati fra segmenti confrontati su `NormalizedBbox` quando entrambi hanno la stessa `GeometryVersion` (`ReceiptExtractionMapper.PositionOverlap`) | `ReceiptGeometryRobustnessTests` (20° e −25° skipped, 8° Applied), `Reads_of_a_normalized_page_are_matched_on_their_exact_boxes_when_versions_agree` |
| L2 opzioni | PASS | parsing rigoroso di `Enabled` (`true`/`false`), `Threads` 1–4, `MaxPixels` letto (4 096–6 000 000); valore non valido = avvio fallito | `Normalization_options_are_parsed_strictly`, `Invalid_normalization_options_stop_the_startup` |
| L3 API vietate | PASS | test di guardia sull'IL di Infrastructure e Api (riferimenti a tipi/membri OpenCvSharp vietati) | `OpenCvBannedApiTests` (verifica anche di vedere `Cv2.WarpPerspective`, quindi non vacuo) |
| L4 input costruiti | PASS | controlli di intervallo sicuri anche con valori non numerici, bordi/omografia/ritaglio/matrici finiti, inversa nel try, `Thin` mai a zero punti, `Score` vuoto = 0, `ArithmeticException` residua → `Rejected`/`degenerate_transform` registrato | 192 pagine costruite e 48 quadrilateri casuali: sempre un esito registrato, mai un'eccezione (esiti nel log del test) |
| L5 oggetto mancante | PASS (parte API omessa) | il normalizzatore sostituisce una riga `Applied` con oggetto mancante o alterato o matrice inutilizzabile con una nuova analisi. Nella vista non c'è un controllo per immagine (costerebbe una lettura di storage); la UI torna già all'originale in caso di errore | test di flusso: matrice corrotta → riga sostituita; oggetto cancellato → riga e oggetto nuovi, vista di nuovo presente |
| L6 riga corrotta | PASS | `ReceiptNormalizedImages.View` restituisce null per una riga inutilizzabile o con eccezione | test di flusso: matrice singolare → `GET` della bozza 200 senza `normalized` |
| L7 box degenere | PASS | box non mappabile → avviso `InvalidBoundingBox` conservato; `NormalizedBbox`/`GeometryVersion` solo se `Bbox` sopravvive | `A_box_that_cannot_be_mapped_keeps_the_warning_and_no_exact_box` |
| L8 versione | PASS | regola in ADR-37 §12: aggiornamenti di OpenCvSharp4/runtime, SkiaSharp, costanti, algoritmo o qualità JPEG ⇒ nuova versione della geometria | ADR |
| L9 runbook e ADR | PASS | operations §7 (derivato normalizzato e righe di geometria nella tabella, cancellazione nel purge), nuovo §12 (interruttore e variabili); ADR: `System.Memory` eliminato dal restore su .NET 10 (non nei lock file), licenze delle terze parti statiche nel `.so` lette dal binario | ADR, runbook |

Cambio di ownership ricevuto a metà lavoro: la prima versione di M2 (684b72e) modificava `ReceiptExtractionTiles.cs`. Quelle modifiche sono annullate in fed8551 e M2 è rifatto lato stage ed estrattore. Nessun hook richiesto a geo-rows: la soluzione usa solo API esistenti (`ReceiptTranscriptionOptions with { MaxAspect }`, `TryReadSize`, `TilesFor`). Vincolo da conservare per geo-rows: tiling e posizionamento dei tagli devono continuare a usare `larghezza × MaxAspect`, perché M2 si basa su questo.

## Modifiche
- `Extraction/ReceiptExtractorStage.cs`: `PagesAsync` (pin), piano normalizzato, `Cost`/`NoCostlier`, `TranscriptionFor`, firma di `IReceiptExtractor.ExtractAsync` con `planningWidth`.
- `Imaging/PageSpacePin.cs` (nuovo), `Imaging/ReceiptPageNormalizer.cs` (`ResolvePinnedAsync`, `Usable`, sostituzione della riga), `Imaging/PageGeometry.cs` (opzioni), `Imaging/ReceiptGeometryAnalyzer.cs` (L1, L4; `Run` ora `internal` per i test), `Imaging/NormalizedSegmentMapper.cs` (L7), `Extraction/ReceiptExtractionMapper.cs` (`PositionOverlap`), `Processing/ProcessingJob.cs`, `ProcessingModel.cs`, `ProcessingJobStore.cs` (`PinPageSpaceAsync`), migrazione `GeoPageSpacePin` + snapshot, `bBasket.Api/Receipts/ReceiptNormalizedImages.cs` (L6).
- Test: `NormalizedPlanCostTests`, `ReceiptGeometryRobustnessTests`, `OpenCvBannedApiTests`, `GeometryFaults` (analizzatore con guasti programmati per dimensione, registrato nell'host condiviso in `IdentityHttpTests.cs`), estensioni di `ReceiptNormalizationFlowTests`, `NormalizedCoordinateTests`, elenchi di migrazioni in `AmountAttestationAuditTests` e `GeoPageGeometryMigrationTests`, firma del fake in `ReceiptExtractionTests`.
- API/OpenAPI: nessun cambiamento di forma (`normalized` già opzionale). Frontend e client generato non toccati.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| test mirati per rilievo (filtri `NormalizedPlanCostTests`, `ReceiptNormalizationFlowTests`, `ReceiptTranscriptionTests`, `ReceiptExtractionTests`, `MigrationTests`, `AmountAttestationAuditTests`, `ReceiptGeometryRobustnessTests`, `NormalizedCoordinateTests`, `OpenCvBannedApiTests`, namespace Imaging) con `BBASKET_TEST_POSTGRES` | .NET 10, PostgreSQL 18 locale | 0 | tutti superati | esiti per commit nel report |
| `dotnet ef migrations has-pending-model-changes` | dotnet-ef 10.0.15 | 0 | nessuna modifica pendente | — |
| suite completa `dotnet test src/backend/bBasket.sln` con `BBASKET_TEST_POSTGRES`, primo giro | idem | 1 | 1341/1342: `ReceiptStorageTests.Upload_is_idempotent...` contava 4 oggetti rimossi invece di 3 | causa: il blocco L5 del test di flusso lasciava orfano l'oggetto della riga sostituita, con mtime già retrodatata dal test; correzione 7e6a858 (sweep dentro il test di flusso e verifica della rimozione), non un difetto del codice |
| suite completa, secondo giro su 7e6a858 | idem | 0 | 1342/1342 superati, 2 m 19 s | log in scratchpad |

Non eseguito: nessuna trascrizione reale (vietate le chiamate AI). Che i tile più stretti del normalizzato si leggano bene quanto quelli del derivato è un'argomentazione (stessa carta senza sfondo), non una misura dal vivo.

## Blocchi/rischi
- Una riga sostituita (L5) produce un oggetto nuovo: se la codifica JPEG non fosse identica byte per byte, un job già fissato sulla riga vecchia ricadrebbe sul derivato con `CheckpointMismatch` esplicito. Il caso è raro (oggetto cancellato durante un job) e l'esito è visibile.
- L'interruttore spento non ferma i job già fissati sul normalizzato: è voluto (M1), ed è documentato in ADR §9/§11 e nel runbook §12.
- L1 cambia l'esito dell'analizzatore senza incrementare `geometry-v1`: è l'eccezione dichiarata in ADR §12, valida solo perché nessuna riga è stata prodotta fuori dallo sviluppo. Se il coordinatore preferisce `geometry-v2` serve una riga di codice e l'aggiornamento dei test.
- `IdentityHttpTests.cs` (host di test condiviso) registra ora l'analizzatore con guasti programmati: delega a quello reale se non c'è un guasto programmato per quella dimensione.

## Ripresa
Prossimo passo: review del coordinatore, merge in `dev` locale, rigenerazione OpenAPI (attesa senza differenze). Da non rifare: misure sui campioni (G5, M2). Checklist: diff rivisto, test registrati, segreti e dati reali esclusi (solo numeri dai campioni privati), handoff persistito; il coordinatore aggiorna board e LATEST.
