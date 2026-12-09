# Ri-verifica di sicurezza e integrità — correzioni GEO-G4c sull'albero consolidato

- Data: 2026-12-08
- Revisore: subagente indipendente in sola lettura (claude-opus-5-5, effort non esposto). Nessuna correzione di codice, nessun commit, nessuna chiamata AI.
- Albero verificato: `829ec71` (checkout distaccato dedicato), cioè dopo la revoca parziale di G1/G2 (merge `aa28007`, revert `e75d517` di `92f774e`).
- Documenti di riferimento: [review G4/G4b](20261207-GEO-G4-security-review.md) (M1, M2, L1–L10), [handoff G4c](../handoffs/20261207-GEO-G4c-review-fixes.md), ADR-37 in `docs/adr/DECISIONS.md`.
- Questa ri-verifica sostituisce quella precedente, interrotta per limite d'uso e rimasta senza verdetto.

## Verdetto

**APPROVE WITH RESIDUALS.** Nessun rilievo bloccante.

M1 e M2 reggono sull'albero consolidato anche con il tiling ripristinato. Lo dimostrano la lettura del codice, una sonda dedicata e i test esistenti rieseguiti. Anche L1–L9 sono chiusi.

Restano due rilievi nuovi di gravità bassa (N1, N2) e tre note informative (N3–N5). Nessuno può far apparire verificato un importo sbagliato. Il loro effetto è perdere segmenti già pagati in modo esplicito (`CheckpointMismatch`) oppure consumare CPU in modo limitato.

## Contesto: la revoca di G1/G2

Dopo la revoca, `ReceiptTileCuts` non esiste più (`git ls-files` e `git grep` vuoti). `ReceiptExtractionTiles.cs` è identico alla versione precedente a G1/G2: l'ultimo commit che lo tocca è `35c20ad`.

Il piano dei tile è `ReceiptTranscriptionOptions.Plan` (`src/backend/bBasket.Infrastructure/Extraction/ReceiptExtractionBudget.cs:45-55`):
- una banda sola se `height <= width × MaxAspect`;
- altrimenti bande bilanciate con limite `width × MaxAspect`, al massimo `MaxTiles` = 6.

Non ci sono più tagli posizionati. Il vincolo da cui dipende la correzione M2 (tiling basato su `larghezza × MaxAspect`) è quindi soddisfatto dal codice ripristinato, ora più semplice di quello di G1/G2.

## Esito per rilievo

| ID | Esito | Prove |
|---|---|---|
| M1 — spazio della pagina fissato per job | **VERIFIED** (residuo N1) | `ReceiptExtractorStage.cs:248-272` (`PagesAsync`): il pin si scrive una volta prima di budget e segmenti. Vince la prima scrittura, con fence sull'esecuzione (`ProcessingJobStore.cs:112-122`). I tentativi successivi usano `ResolvePinnedAsync` (`ReceiptPageNormalizer.cs:81-113`), che ignora interruttore e analizzatore e cerca esattamente versione e hash dell'oggetto. Un job pre-G4c con checkpoint resta sul derivato. Test di flusso con PostgreSQL superati: `Transient_normalizer_failure_keeps_the_job_on_the_derivative_across_attempts`, `Pinned_normalized_page_survives_a_retry_and_a_disabled_switch` (tentativo 2 reale, nessun `CheckpointMismatch`, nessuna nuova analisi). |
| M2 — mai più chiamate AI per una pagina normalizzata | **VERIFIED** | Segmenti pianificati sulla larghezza del derivato (`ReceiptExtractorStage.cs:278-293`). `NoCostlier` (`:306-312`) ricade sul derivato se il piano normalizzato costa di più in segmenti o chiamate. `TranscriptionFor` (`:72-79`) porta `MaxAspect` a `ceil(MaxAspect·P/w)`, quindi `w × MaxAspect' ≥ P × MaxAspect` e, essendo il piano monotono nel limite, i tile reali sono al massimo quelli riservati. **Sonda** (sotto): 2388 forme × 6 configurazioni di `Extraction:Transcription`, con conteggio reale delle letture di `ReceiptTranscription.ReadAsync` su JPEG veri. Risultato: **0 casi** con chiamate reali oltre il costo del derivato e **0 casi** oltre quanto lo stage sottrae al budget residuo. 2243 pagine restano normalizzate, 145 ricadono sul derivato. Il tetto rigido resta comunque in `ProcessingJobStore.cs:54,79` (`CallsUsed >= CallBudget`). |
| L1 — angolo dei bordi e duplicati | **VERIFIED** | Rotazione sintetica: 0°, 6°, 10°, 14° e −14° `Applied`; 15,5°, 20°, 30° e −16° `Skipped/edge_angle`. Nel fuzz ogni `Applied` ha un angolo del bordo ≤ 15°. I duplicati si confrontano sui box esatti a parità di versione (`ReceiptExtractionMapper.cs:193-194, 535-538`). Nello stesso job i box esatti vengono dalla stessa pagina fissata. |
| L2 — parsing delle opzioni | **VERIFIED** (nota) | `PageGeometry.cs:78-93`: `Enabled` accetta solo un booleano; `Threads` tra 1 e 4; `MaxPixels` tra 4 096 e 6 000 000; ogni altro valore ferma l'avvio. Test superati. Nota: un valore vuoto (variabile d'ambiente dichiarata senza valore) vale il default `true`. |
| L3 — API OpenCV vietate | **VERIFIED** (nota N3) | `OpenCvBannedApiTests` superato e non vacuo (vede `Cv2.WarpPerspective`). Copre `Cv2`/`Mat` (codec) e i tipi `VideoCapture`, `FileStorage`, `ImreadModes`; `new Mat(path)` viene intercettato attraverso `ImreadModes`. |
| L4 — input costruiti ad arte | **VERIFIED** | Fuzz di 720 immagini sintetiche (rumore, scacchiera, quadrilateri, righe verticali e orizzontali, bianco, nero; da 64 a 2449 px, RGBA/BGRA): **0 eccezioni** sia dall'analizzatore sia dal rilevatore di righe. Ultima difesa in `ReceiptGeometryAnalyzer.cs:79` (`ArithmeticException` → `Rejected/degenerate_transform`). Caso peggiore dell'analizzatore 534 ms (2400×2400, build Debug). |
| L5 — oggetto mancante | **VERIFIED** | `ReceiptPageNormalizer.cs:52-63`: una riga `Applied` con oggetto mancante, hash diverso o matrice inutilizzabile viene cancellata e rianalizzata. Test di flusso superato. Lato API resta il 404 dichiarato in ADR-37 §8; la UI torna all'originale. |
| L6 — riga corrotta | **VERIFIED** | `ReceiptNormalizedImages.cs:41-58`: `View` restituisce null per righe inutilizzabili o con eccezioni aritmetiche; test di flusso superato. |
| L7 — box degenere | **VERIFIED** | `NormalizedSegmentMapper.cs:88-118`: avviso `InvalidBoundingBox` conservato; `NormalizedBbox` e `GeometryVersion` solo quando `Bbox` sopravvive. |
| L8 — regola della versione | **VERIFIED** (solo documentale) | ADR-37 §12. È una regola di processo, nessun controllo automatico. |
| L9 — runbook e ADR | **VERIFIED** | `docs/runbooks/operations.md:76` (tabella) e `:88` (cancellazione per workspace con le righe di geometria); ADR-37 §1 (licenze, `System.Memory`). |
| L10 — note sulle risorse | **NOT CHECKED** come correzione (era informativo) | Il lock nativo resta (`ReceiptGeometryAnalyzer.cs:67`). Picco del processo di fuzz 786 MB: vedi N2. |

## Migrazioni

`GeoPageGeometry`:
- additiva: nuova tabella `personal.receipt_page_geometries` con check di coerenza `Applied`/fallback;
- indice unico `(workspace_id, derived_sha256, geometry_version)` e indice unico filtrato su `normalized_key`;
- tabella vuota alla creazione, nessun lock lungo.
- `Down` elimina la tabella. Gli oggetti normalizzati restano senza riferimento e lo sweep li rimuove. Le evidenze già salvate conservano `originalBox` (spazio del derivato), quindi nessuna evidenza perde significato.

`GeoPageSpacePin`:
- una colonna `jsonb` nullable senza default su `processing.jobs`, aggiunta solo come metadato in PostgreSQL;
- `Down` elimina la colonna; il codice precedente non la legge.

Prove:
- `GeoPageGeometryMigrationTests` superato: up, check, down fino alla migrazione precedente con le tabelle iniziali ripristinate, colonna rimossa;
- `dotnet ef migrations has-pending-model-changes`: exit 0, nessuna modifica pendente.

Le migrazioni sono sicure e reversibili.

## Endpoint dell'immagine normalizzata

`ReceiptStorageEndpoints.cs:27-28, 129-146`.

Isolamento:
- stesso gruppo e stessa policy `BasketPolicies.Workspace` dell'originale;
- riga immagine e riga di geometria lette attraverso il filtro globale per workspace (`BasketDbContext.cs:133-142`, `ReceiptPageGeometryRecord : IWorkspaceOwned`);
- storage aperto con il workspace dell'attore: doppio isolamento.

Intestazioni: `CSP default-src 'none'; sandbox` e `nosniff`. Con l'interruttore spento risponde 404.

Test superati:
- accesso da un altro workspace → 404 (`ReceiptNormalizationFlowTests`);
- la matrice di autorizzazione enumera tutte le rotte, inclusa questa (`AuthorizationMatrixTests`).

L'autorizzazione è identica a quella dell'originale.

## Rilievi nuovi

### N1 — BASSO (integrità e costo): un errore transitorio durante la lettura del pin ricade in silenzio sul derivato

`ReceiptPageNormalizer.ResolvePinnedAsync` (`ReceiptPageNormalizer.cs:107-112`) cattura qualunque eccezione che non sia un annullamento richiesto e restituisce la pagina sul derivato corrente. Lo fa anche per un errore transitorio del database o dello storage, non solo per una riga assente o non utilizzabile.

Scenario:
1. Il tentativo 1 fissa la pagina sul normalizzato e salva il checkpoint del segmento 0. Poi un errore AI transitorio interrompe il job.
2. Al tentativo 2 la lettura di `page_space_json` riesce, ma la query sulla riga di geometria fallisce per un timeout o un blip di connessione.
3. La pagina viene pianificata sul derivato. I checkpoint del normalizzato non corrispondono più e diventano `CheckpointMismatch`, cioè segmenti pagati e persi.
4. I segmenti restanti vengono letti nello spazio del derivato con il budget calcolato sul normalizzato, quindi possono diventare `BudgetExceeded`.

È esattamente il modo di guasto di M1, riaperto dal percorso d'errore.

L'esito è visibile: anomalia `CheckpointMismatch`, avviso nel log. Non appare mai un importo sbagliato come verificato.

Prova: la sonda `M1_pinned_resolution_falls_back_to_derivative_on_database_error`, con database irraggiungibile e pin normalizzato, restituisce `page.Normalized=False`.

Correzione suggerita:
- ricadere sul derivato solo per gli esiti che riguardano i dati (riga assente, `Usable` falso, hash diverso);
- lasciare propagare le eccezioni di infrastruttura (`DbException`/`NpgsqlException`, `TimeoutException`), così il tentativo fallisce in modo transitorio e viene ripetuto con lo stesso pin.

### N2 — BASSO (risorse, superficie G5): il rilevatore di righe costa più dell'analizzatore e gira fuori dal lock

`NormalizedPageRows.Detect` è chiamato da `ReceiptPageNormalizer.cs:205`, una volta per derivato e versione, solo se `Applied`. È codice gestito, sincrono e non annullabile, e gira fuori dal `Gate` dell'analizzatore.

Nel fuzz (build Debug) il caso peggiore è stato **2975 ms** su 2400×2400 con carta rumorosa, contro i 534 ms dell'analizzatore. Il picco del processo di test è stato 786 MB, contro i 446 MB misurati in G4, dove il rilevatore non c'era.

Un utente autenticato può caricare pagine costruite per essere `Applied` e rumorose e occupare un thread per circa 3 s per pagina. Con job concorrenti i rilevatori girano in parallelo.

L'impatto è limitato: ambiente privato, account pre-provisionati, una sola esecuzione per derivato, limite di pagine per scontrino.

Correzione suggerita:
- misurare in Release;
- se il dato si conferma, eseguire il rilevamento sotto lo stesso gate oppure con un limite di pixel o di tempo.

### N3 — INFO: il test di guardia L3 non copre le P/Invoke dirette

`OpenCvSharp.dll` espone in `OpenCvSharp.Internal.NativeMethods` i punti d'ingresso `imgcodecs_imread`, `imgcodecs_imwrite` e simili (6 occorrenze di `imgcodecs_imread` trovate con `strings`). Il test guarda solo `Cv2`, `Mat` e alcuni tipi. Una chiamata diretta a `NativeMethods.imgcodecs_*` passerebbe.

Correzione suggerita: vietare anche i membri `OpenCvSharp.Internal.NativeMethods.imgcodecs_*` e `videoio_*`.

### N4 — INFO: limiti di byte diversi per l'oggetto normalizzato

La prima risoluzione accetta fino a 15 MB (`ReceiptPageNormalizer.cs:137`, `ReceiptImageLimits.MaxImageBytes`). Il tentativo fissato e lo stage rileggono con `ReadDerivedAsync`, che accetta al massimo 8 MB (`ReceiptExtractionTiles.cs:10`).

Un normalizzato fra 8 e 15 MB verrebbe letto al tentativo 1 e diventerebbe `DerivedImageUnavailable` ai tentativi successivi. In pratica il caso non è raggiungibile: il normalizzato ha meno pixel del derivato, che a sua volta deve stare sotto gli 8 MB per essere analizzato. Conviene comunque allineare i due limiti.

### N5 — INFO (documentazione): riferimenti ai tagli rimossi

Tre testi descrivono ancora il codice revocato:
- il commento di `HarnessReceiptExtractor.TranscriptionFor` (`ReceiptExtractorStage.cs:66-71`, «band plan and cut placement alike»);
- ADR-37 §10 («bande e tagli»);
- l'handoff G4c (`ReceiptTileCuts`).

L'invariante su cui poggia M2 va scritta nell'ADR in termini del piano attuale: per ogni modifica futura del tiling deve valere `tiles(w, h, MaxAspect·P/w) ≤ tiles(P, h, MaxAspect)`. `NormalizedPlanCostTests` la protegge solo per alcune altezze; la griglia della sonda mostra che regge in generale con il codice attuale.

## Errori, log e dati salvati

- **Percorsi d'errore.**
  - `ResolveAsync` ricade sul derivato per ogni errore prima del pin: è una scelta coerente, perché lo spazio viene fissato dopo.
  - Lo stage cattura solo `IOException`, `UnauthorizedAccessException` e `ReceiptStorageException` (`ReceiptExtractorStage.cs:224`); le altre eccezioni propagano.
  - L'unica eccezione catturata che sposta lo spazio è quella di N1.
- **Log.** Contengono solo identificativi, dimensioni, stato, motivo, tempi e tipo dell'eccezione (`ReceiptPageNormalizer.cs:57, 69, 92, 103, 109, 186, 228, 234`). Nessun testo, nessun pixel, nessun percorso.
- **Database.**
  - `page_space_json` contiene indice di pagina, hash del derivato e del normalizzato e versione: niente che non sia già salvato altrove.
  - `details_json` e `rows_json` contengono solo geometria e metriche.

## Sonda e comandi

La sonda è un file temporaneo, non committato, nel checkout di revisione: `tests/bBasket.Api.Tests/Imaging/ZzSecRevProbe.cs`. Contiene:
- la griglia M2, con conteggio reale delle letture di `ReadAsync`;
- il percorso d'errore di M1 con database irraggiungibile;
- la rotazione;
- il fuzz ripreso da `G4c-ScratchSecurityProbe.cs.txt`, con verifica di zero eccezioni.

| Comando | Exit | Esito |
|---|---|---|
| `git rev-parse HEAD` (checkout di revisione) | 0 | `829ec71d93f5c85f9ed4fec927c7f41f58e3a170` |
| `docker run -d --name bbasket-secrev-pg-20261208 … -p 127.0.0.1:<porta>:5432 postgres:18.7` | 0 | container usa e getta, solo loopback |
| `dotnet build tests/bBasket.Api.Tests/bBasket.Api.Tests.csproj -c Debug` | 0 | 0 avvisi, 0 errori |
| `dotnet test … --filter FullyQualifiedName~ZzSecRevProbe` | 0 | 4/4: M2 0 violazioni su 2388 casi; M1 ricaduta confermata (N1); rotazione come in tabella; fuzz 720 casi, 0 eccezioni, analizzatore ≤ 534 ms, rilevatore ≤ 2975 ms, picco 786 MB |
| `dotnet test … --filter "(Imaging senza sonda) \| ReceiptExtractionTests \| MigrationTests \| AmountAttestationAuditTests \| ReceiptTranscription \| ReceiptStorageTests \| AuthorizationMatrixTests"` con `BBASKET_TEST_POSTGRES` | 0 | 128/128 superati |
| `dotnet ef migrations has-pending-model-changes` (dotnet-ef 10.0.15) | 0 | nessuna modifica pendente |
| `strings OpenCvSharp.dll \| grep -c imgcodecs_imread` | 0 | 6 (N3) |
| `docker stop` / `docker rm bbasket-secrev-pg-20261208` | 0 | container rimosso |

**Non eseguito:**
- suite completa (fuori ambito: i filtri coprono ogni file toccato da G4c);
- misure in Release;
- immagini reali e chiamate AI (vietate).

Container della demo (`bbasket_dev-*`) e altri container non toccati.
