# Handoff GEO-INT-fix / PB (R2) + PA (R1, R3, S1, S2, S3, F2b) / subagent developer

- Timestamp UTC: 2026-12-10
- Parent session ID / task packet path: coordinatore GEO-INT; packet nel messaggio del coordinatore, piano [GEO-INT-PLAN](../execution/GEO-INT-PLAN.md)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261209-GEO-INT-fix.md` sul branch `feature/geo-int-refiner`
- Active lock paths / claimed UTC: nessuno a fine lavoro
- Autore/role (coordinator/subagent): subagente sviluppatore
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown dal coordinatore / claude-opus-5-5, effort Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0; due interruzioni per limiti d'uso e una compattazione del contesto
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: worktree `.claude/worktrees/geo-int-fix`. PB `feature/geo-int-overlap`: 173287a → af026a6. PA `feature/geo-int-refiner`: da PB → HEAD del branch (questo handoff incluso)
- Assigned task, R IDs, gate, owner: GEO-INT PB (R2) e PA (R1, R3, S1, S2, S3, F2b, A0), owner coordinatore GEO-INT
- Stato proposto: REVIEW (criteri del mandato verificati; serve review indipendente prima delle PR verso `dev`)
- Handoff precedenti consultati: 20261209-GEO-INT-plan, 20261208-GEO-consolidated-amount-integrity (review)
- Spec/ADR e versione consultate: ADR-36 (spatial-v2), GEO-INT-PLAN §2, §4, §5

## Scope e risultato
Obiettivo: nessun Verified falso, nessuna riga persa in silenzio, nessun doppio conteggio. Il rapporto dei Verified non è un obiettivo. Fuori scope: WIP G1/G2 (abbandonato per decisione del committente) e W1.

**PB (R2), commit 9a39e09.**
- Identità di riga nella sovrapposizione fra segmenti (`ReceiptExtractionMapper.MatchOverlap`): uno a uno, per posizione, indipendente dalla qualità del box; i dubbi diventano `UnresolvedOverlap` con copertura incompleta.
- Fusione delle tile (`ReceiptTranscription.Merge`): i gruppi di riga spezzata richiedono box affiancati; una lettura scartata è rappresentata solo da una lettura tenuta.
- Diagnosi: i duplicati nascevano nel mapper (IoU ≈ 0,74 con 3 px di rumore); la perdita silenziosa di A13 nasceva nel merge delle tile.

**PA.** Commit 9f244f0 (checkpoint non verificato), 3be82e3, 7527976, 837b580.
- `refine-v2`: veto fail-closed sulla promozione a Refined (`ReceiptRefinerVeto.cs`). Motivi:
  - `tilt`: deriva > ¼ del passo, misurata con `rows-v1`;
  - `undelimited`: gruppo multiriga;
  - `unread-row`: sequenza di box a riga singola. Esclude carta di sfondo, logo e QR tramite il filtro testo di `rows-v1`, e le righe tagliate dal bordo dell'immagine;
  - `contested`;
  - `unmeasured`.
- Usa solo inchiostro, conteggio delle righe e posizione dei box.
- F2b: un passo oltre metà immagine non si raffina; raggio di smussatura limitato.
- Provenienza: campo `Refiner = "refine-v2"`.
- Diagnostica: stadio `refiner-vetoes` (motivo, righe, deriva, passo; nessun testo).
- A0: la probe con box `Detected` in due colonne su pagina inclinata ha dato Verified falsi (9 su 10 a 2,5°, 3° e −3°). Correzione: sulla stessa misura di inclinazione i box `Detected` diventano `Estimated` (`tilt-detected`); `spatial-v2` resta invariata. Nota ADR-36 aggiunta in `docs/adr/DECISIONS.md`.
- Correzioni emerse dalla misura combinata: il veto riportava a galla box stimati con rumore.
  - Merge delle tile: `SamePlace` richiede una colonna condivisa.
  - Mapper: registrazione dell'offset di un segmento letto spostato in blocco. Richiede almeno 3 corrispondenze concordi e non perde nessun abbinamento del primo passaggio.

Criteri:

| Criterio | Esito |
|---|---|
| Test di correzione falliscono su 173287a e passano dopo | PASS: 33 falliti sulla base (filtri RefinerVeto, RecordedCases, GeoMatrix); il test di registrazione fallisce senza registrazione |
| Skip rimossi per R1, R2, R3, S1, S2, S3, F2b | PASS; restano solo i 2 casi W1 |
| Release `-warnaserror` | PASS |
| Suite completa con PostgreSQL | PASS (vedi sotto) |
| Matrice combinata non peggiore di cc17bd2 | PASS |
| Pagine dritte e normalizzate senza perdita di Verified | PASS |

## Modifiche
- `src/backend/bBasket.Infrastructure/Extraction/`:
  - `ReceiptExtractionMapper.cs`: MatchOverlap, registrazione;
  - `ReceiptExtractionTiles.cs`: Merge, SamePlace/SharedColumn, osservatore dei veti;
  - `ReceiptBoxRefiner.cs`: Version, Refine con collettore, F2b, `tilt-detected`;
  - `ReceiptRefinerVeto.cs`: nuovo;
  - `ReceiptExtractorStage.cs`: provenienza e osservatore.
- `Ai/AiTypes.cs`: `AiEvidenceProvenance.Refiner`, opzionale, omesso se nullo.
- `Diagnostics/`: stadio `refiner-vetoes`, `SegmentDiagnosticsCapture.ObserveVetoes`.
- Test:
  - `tests/bBasket.Api.Tests/Extraction/OverlapIdentityTests.cs`: 14 casi;
  - `RefinerVetoTests.cs`: 14 casi;
  - Skip rimossi in `Integrity/GeoMatrixIntegrityTests.cs` e `RecordedCasesIntegrityTests.cs`;
  - `IntegrityDefects.cs` ridotto a W1.
- Nessuna migrazione, nessun cambio di API pubblica o di OpenAPI. Il checkpoint jsonb acquisisce il campo additivo `Refiner` nella provenienza.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release -warnaserror --no-incremental` (PB af026a6) | .NET 10, locale | 0 | 0 avvisi, 0 errori | console |
| `dotnet test tests/bBasket.Api.Tests -c Release` con `BBASKET_REQUIRE_POSTGRES=true` (PB af026a6) | postgres:18.7 usa e getta | 0 | 1379 superati, 0 falliti, 20 ignorati | console |
| build sln e test Release `-warnaserror` (PA) | .NET 10 | 0 | 0 avvisi, 0 errori | console |
| `dotnet test tests/bBasket.Api.Tests -c Release` con `BBASKET_REQUIRE_POSTGRES=true` (PA 837b580) | postgres:18.7 usa e getta | 0 | 1414 superati, 0 falliti, 2 ignorati (W1) | console |
| filtri RefinerVeto, RecordedCases e GeoMatrix su 173287a | worktree base | 1 | 33 falliti (attesi) | console |
| matrice differenziale (60 casi × 2 spazi, probe scratch non committata) | fake transcriber, immagini sintetiche | 0 | vedi tabella | TSV in scratch |

Matrice combinata. D = derivato, N = normalizzato; i valori sono somme sui casi.

| Albero | Spazio | Verified | Verified falsi | persi | silenziosi | duplicati | doppio conteggio | errati | riconciliati |
|---|---|---|---|---|---|---|---|---|---|
| base cc17bd2 | D | 1218 | 6 | 3 | 1 | 32 | 20 | 74 | 27/70 |
| base cc17bd2 | N | 1182 | 0 | 0 | 0 | 0 | 0 | 32 | 27/50 |
| PA+PB | D | 832 | 0 | 0 | 0 | 12 | 0 | 52 | 33/70 |
| PA+PB | N | 1182 | 0 | 0 | 0 | 0 | 0 | 32 | 27/50 |

Esiti sull'importo dovuto:
- Nessun caso ha l'importo dovuto più lontano dal vero rispetto alla base.
- Nessun caso supera il vero: erano 8 sulla base.
- S-H2-a5 derivato ora ha un importo dovuto; sulla base mancava.

Verified per layout (base → PA+PB):
- Pagine dritte (|angolo| ≤ 1°), tutte invariate:
  - L: Auto 318, derivato 278;
  - S: Auto 132, derivato 88;
  - T: 22/22.
- Pagine inclinate:
  - L: Auto 556 → 556, derivato 407 → 240;
  - S: Auto 176 → 176, derivato 111 → 22;
  - T: 23 → 0 in entrambi gli spazi;
  - TL: 122 → 80 in entrambi gli spazi.
- Le perdite riguardano solo le pagine non normalizzate inclinate di almeno 2°: è il veto `tilt` previsto.

Non eseguiti:
- smoke Compose e UI: nessun cambio di frontend o API;
- foto reali e chiamate AI: vietate dal mandato.

## Blocchi/rischi
- Righe identiche più vicine del rumore e senza ancora distinta: rilevate solo dalla regola della banda condivisa. Sono segnalate (`UnresolvedOverlap`), mai silenziose.
- La correzione `SharedColumn` del merge delle tile è coperta solo dalla matrice differenziale, senza test permanente dedicato.
- Il limite `tilt-detected` dipende dall'angolo di `rows-v1`. Se non si misura nessuna riga, i box `Detected` restano tali, come in `spatial-v2`.
- Restano 12 duplicati sui casi L-H2 derivati inclinati. Sono già presenti sulla base, sono segnalati e non generano doppio conteggio.
- W1 resta aperto.
- Il container `bbasket-fix-pg` e il worktree scratch della base vengono rimossi a fine lavoro.

## Ripresa
- Prossimo passo: review indipendente (integrità e qualità), poi PR di `feature/geo-int-overlap` e `feature/geo-int-refiner` verso `dev` nell'ordine del §5 del piano.
- Non rifare: la diagnosi di R2, la probe A0 e la misura della matrice.
- Checklist:
  - diff rivisto e privo di segreti;
  - test registrati;
  - handoff persistito;
  - TASKBOARD e LATEST non toccati: li aggiorna il coordinatore.

## Correzioni della review 2026-12-10 (checkpoint interrotto per limite d'uso)
- Fatto, verificato solo con i filtri mirati (157 superati, 2 falliti) prima dell'ultima modifica:
  - M1: registrazione dell'offset nel mapper da ancore a testo univoco;
  - M2: la riga tagliata dal bordo vale come delimitazione solo se nessuna colonna la legge;
  - R-B: deriva come massimo fra la pendenza mediana e la seconda riga più ripida, sulla sua larghezza d'inchiostro;
  - R-D: nel merge, righe identiche non appaiate o in numero diverso rendono il layout incompleto;
  - B3: test permanente per `SharedColumn`;
  - nuovi test permanenti M1, M2, R-B, R-D e casi `L-H2/L-H0/TL-H0-jit8-a2.5`.
- Resta da fare:
  - compilare e verificare la registrazione dell'offset fra tile nel merge (`Register`/`Entry.Shift`, non ancora compilata). Serve a chiudere la perdita silenziosa di `L-H0-jit8-a2.5` e `TL-H0-jit8-a2.5`, che fallisce anche su dev;
  - confermare che i test nuovi falliscano su origin/dev;
  - misura combinata estesa contro `matrix-dev.tsv` (scratch: 125 casi × 2 spazi già misurati su origin/dev fc74672);
  - build `-warnaserror`, suite completa con PostgreSQL, aggiornamento delle tabelle di questo handoff.
