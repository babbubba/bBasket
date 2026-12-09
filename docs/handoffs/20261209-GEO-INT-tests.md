# Handoff GEO-INT-tests / GEO-INT / subagent sviluppatore test

- Timestamp UTC: 2026-12-09
- Parent session ID / task packet path: sessione coordinatore integration/geo-safe; task packet nel prompt del coordinatore (nessun file)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261209-GEO-INT-tests.md nel worktree .claude/worktrees/geo-int-tests, branch feature/geo-int-tests (pushato)
- Active lock paths / claimed UTC: nessuno; ownership di tests/bBasket.Api.Tests/Extraction/Integrity/ e della riga env in .github/workflows/ci.yml rilasciata
- Autore/role (coordinator/subagent): subagente
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: richiesto Unknown / effettivo claude-opus-5-5, effort Unknown; sviluppo test
- Escalation (prior attempts, cause, next model) / delegation count: nessuna escalation; 0 deleghe; una compaction e una interruzione per limite d'uso
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): feature/geo-int-tests in .claude/worktrees/geo-int-tests; start cc17bd2 (origin/dev); end = commit di questo handoff (test 5b216cd..173287a)
- Assigned task, R IDs, gate, owner: GEO-INT test di regressione per integrità importi (E1-E10, B1-B4, S1-S4, R1-R3, W1, F2b, retry, rielaborazione a due job); owner subagente
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW
- Handoff precedenti consultati: docs/handoffs/LATEST.md (via coordinatore)
- Spec/ADR e versione consultate: docs/reviews/20261208-GEO-consolidated-amount-integrity.md, docs/reviews/20261208-GEO-integrity-probes/*, docs/reviews/20261207-GEO-G1-G2-integrity-review.md, docs/execution/WORKFLOW.md («Integrazione e pulizia Git»)

## Scope e risultato
Obiettivo: trasformare le sonde in test permanenti e discriminanti nella CI, più la rielaborazione a due job. Non-scope: nessuna correzione di produzione (src/ invariato, `git diff src` vuoto).

Cartella `tests/bBasket.Api.Tests/Extraction/Integrity/`:
- `RecordedCasesIntegrityTests` (senza DB): E1, E1b, E2(0,6), E2b×5, E3 0,2/0,4/0,6, E5×3 varianti, E5b, E5c, E5d×2, E6, E7a, E7b, E8, E8b, E10 1°/2° attivi; skip: E2 ±1,1 e E3 0,8/1,0 (S3), E4/E4b (S2), E7c ×4 (R3), E10 2,5°/3°/-3° (S1), F2b ×3 (timeout 5 s con `Task.WhenAny`, non può bloccare la CI).
- `GeoMatrixIntegrityTests` + `GeoPipeline` + `GeoReceipt` (PostgreSQL, collection propria `IntegrityDatabase` con DB `integrity_<hex>` creato e cancellato): pipeline reale (analizzatore OpenCV, piano dello stage, tile merge, assembler, mapper, ledger) con trascrittore fake e interprete oracolo. Invarianti: nessun Verified falso, nessun doppio conteggio, nessuna perdita silenziosa, nessun duplicato non segnalato, Reconciled solo sul totale vero; casi puliti anche righe=articoli, Reconciled, copertura completa e spazio letto atteso. 21 attivi (normalizzata e derivata, ±3°, keystone, jitter 3/5 px, celle H2/righe H0, NEIGH); 12 skip: R1 ×4, R2 ×6, W1 ×2.
- `ReprocessIntegrityTests` (collection `IdentityDatabase`, test host reale, Quartz, fixture transcriber, foto sintetica 800x2400 a 2 segmenti, ITEM OVERLAP nella sovrapposizione):
  - Retry, i 5 scenari di RetrySettingChangeProbe: A, D ed E concorrenti in un test; B e C come casi separati. Atteso: A/B/C 3 righe, 6,50, nessun flag; D solo OVERLAP+B con CheckpointMismatch e copertura incompleta; E solo A+OVERLAP con DerivedImageUnavailable e incompleta.
  - Rielaborazione a due job, nei due ordini (on→off, off→on): upload, job 1, conferma, cambio dell'impostazione, reprocess job 2, conferma. Asserzioni:
    - per ogni bozza e revisione 3 righe e 6,50, senza duplicati;
    - pin per job coerente con l'impostazione;
    - 2 checkpoint per job;
    - fonti prezzo della revisione 1 tutte Withdrawn, 3 fonti live solo della revisione 2, LineVersion/LineIdentity distinte, ObservationId mai condivisi.
  - Esito: PASS su dev, nessun difetto emerso.
- `IntegrityCiGuardTests` + `BBASKET_REQUIRE_POSTGRES: "true"` nel job backend: la CI fallisce se manca il DB invece di saltare i test PostgreSQL. Nessun filtro esclude i nuovi test (`dotnet test` senza `--filter`).

Criteri:
- sonde→test permanenti: PASS.
- discriminazione dei casi attivi: PASS, salvo E2b(0,6,0) (vedi rischi).
- skip con motivo e fallimento per la ragione giusta: PASS.
- due job: PASS.
- CI: PASS in locale (il run CI remoto lo esegue il coordinatore sulla PR).

## Modifiche
Commit:
- 5b216cd recorded cases
- 0e2bd1e matrice
- 0793944 retry/reprocess
- 173287a CI guard
- più il commit di questo handoff.

Diff: 9 file, +1678 righe. Solo test e CI, nessun contratto modificato. Motivi degli skip in `IntegrityDefects.cs`: chi corregge un difetto rimuove lo Skip delle varianti che chiude.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet build src/backend/bBasket.sln -c Release -warnaserror` | .NET 10.0.404 | 0 | 0 avvisi, 0 errori | log locale |
| suite completa `dotnet test ... -c Release` con BBASKET_TEST_POSTGRES + BBASKET_REQUIRE_POSTGRES=true | postgres:18.7 usa e getta | 0 | 1386 test, 1360 superati, 26 ignorati (tutti GEO-INT), 176 s | scratchpad ev/full-suite.txt |
| suite senza `Extraction.Integrity` (baseline, `--filter "FullyQualifiedName!~Extraction.Integrity"`) | idem | 0 | 1308 test superati, 138 s; durata aggiunta dai nuovi test circa 38 s (limite 90 s) | log locale |
| Integrity con Skip rimossi (sed temporaneo, poi ripristino) su dev | idem | 1 | 28 falliti = tutti gli skip, per la ragione giusta: R1 Verified falso A01 1,32; R2 doppio conteggio; W1 copertura incompleta ManualReviewRequired; S1/S2/S3/R3 Refined su riga sbagliata o Verified della riga vicina; F2b timeout 5 s | ev/unskipped-dev.txt |
| RecordedCases sul codice respinto 201b5f6 (worktree detached, rimosso) | — | 1 | 16 falliti attesi: E1, E1b, E2(0,6), E2b(0,6,1)(-0,6,3)(0,55,1), E5 estimated, E5b, E5d×2, E6, E7a, E7b, E8, E8b, E10(2) | ev/rejected-recorded.txt |
| Mutazioni temporanee in src, ognuna ripristinata con `git checkout src` (diff src vuoto verificato dopo ciascuna) | — | 1 ciascuna | vedi elenco sotto | ev/mut-*.txt |
| Guard CI senza DB con REQUIRE=true / con DB | — | 1 / 0 | fallisce / passa | — |

Mutazioni (exit 1 in tutte quelle elencate):
- Raffinatore (ReceiptBoxRefiner):
  - M1: MaxShift 1,5 → E3(0,6), E6.
  - M2: banda della riga successiva → E10(1).
  - M3: bande più basse → E2(0,6), E2b(0,6,1)(0,6,2)(0,55,1), E1, E1b, E6, E7a, E7b, E3(0,6).
  - M4: box un passo più in basso → E3(0,2).
  - M5: finestra larga → E3(0,4).
  - M6: bande più alte → E2b(-0,6,3).
- Tile merge (ReceiptExtractionTiles):
  - M9: dedup per testo nella sovrapposizione → E5 ×3, E5b, E5c.
  - M7/M8 (solo SamePlace largo): nessun fallimento; sono innocui con il taglio deciso dalla posizione.
- Regola spaziale (ReceiptSpatialRules):
  - G2: incerto = stessa riga → E7a, E7b, E10(2).
  - G3: regola aggirata → 6 casi NEIGH attivi della matrice.
- Mapper (ReceiptExtractionMapper):
  - G5: soglia di dedup 0,99 → i 5 test di retry e rielaborazione (riga OVERLAP duplicata).
  - G8: segno dello sconto invertito → 15 casi puliti/overlap della matrice.
- G7, entrambi i tile tengono la stessa lettura (merge) → 4 casi puliti con jitter.
- G9, nessun ritiro delle fonti prezzo alla pubblicazione (PriceProjection) → 2 test di rielaborazione (fonti della revisione 1 non Withdrawn).
- G10, retry che ignora il pin e decide di nuovo la pagina (ReceiptExtractorStage) → 3 test di retry (ITEM A perso con CheckpointMismatch dopo il cambio).
- G6: run non valido (OutOfMemory nel merge mutato), scartato. G1 (tolleranza più larga) e G4 (senza box esatti): nessun fallimento, perché rendono la regola più prudente o l'overlap resta ≥ 0,8.

Live vs fake: nessuna chiamata AI, nessuna foto reale; immagini sintetiche SkiaSharp.

## Blocchi/rischi
- E2b(0,6,0) non è discriminato da nessuna mutazione provata (M1-M6): su dev resta Estimated e nessun raffinatore plausibile lo porta su una riga sbagliata, perché non esiste una riga stampata sotto la tabella. Resta come caso di guardia.
- La rielaborazione e i retry modificano per riflessione il singleton `ReceiptNormalizationOptions.Enabled` (ripristinato nel `finally`). Restano nella collection seriale `IdentityDatabase`: non spostarli in una collection parallela.
- I retry costano circa 10 s ciascuno per il backoff dello store (3 run da circa 10-12 s, A/D/E concorrenti).
- Nessun difetto nuovo emerso dal test a due job.

## Ripresa
- Prossimo passo: il coordinatore apre la PR da feature/geo-int-tests verso dev e verifica il job backend in CI (BBASKET_REQUIRE_POSTGRES attivo).
- Chi corregge R1/R2/R3/S*/W1/F2b parte da questo HEAD senza riscrivere la storia e rimuove solo gli Skip delle varianti chiuse.
- Checklist: diff rivisto, test registrati, segreti esclusi (solo la password usa e getta già pubblica in ci.yml), handoff persistito, worktree tests-rejected rimosso, container bbasket-tests-pg rimosso a fine sessione. TASKBOARD/LATEST non toccati.
