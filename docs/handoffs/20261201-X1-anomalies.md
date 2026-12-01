# Handoff M3 / X1 / backend-AI + PWA

- Timestamp UTC: 2026-12-01T01:30Z.
- Parent session ID / task packet path: M3, follow-up approvato di [T18](20261201-T18-live-coordinator.md) (limiti in [evidenza](../evidence/20261201-T18-live-two-stage.md)); T18 non riaperto.
- Handoff file destination: questo file, worktree `bBasket-x1` (branch `feature/x1-extraction-anomalies`).
- Active lock paths / claimed UTC: rilasciati (Extraction/*, Processing/*, Ai/AiTypes+Contracts+Schemas, `Api/Receipts` solo OpenAPI, PWA `receipts/receipt-detail*`).
- Autore/role: subagente backend/AI (+ UI minima).
- Requested / actual model ID and effort: sonnet / high; actual Unknown.
- Escalation / delegation count: 0 / 0.
- Usage metrics: NOT AVAILABLE.
- Branch/worktree, start HEAD, end HEAD: `feature/x1-extraction-anomalies`, start `62f10bf` (dev), end = commit di chiusura X1 (vedi `git log`).
- Assigned task, R IDs, gate, owner: X1, R-02/R-04/R-08 (estrazione, revisione, budget), post-G2.
- Stato proposto: DONE candidate (live non rieseguito per vincolo: solo fake e fixture sintetiche).
- Handoff precedenti consultati: T18 live coordinator.
- Spec/ADR consultate: 04 (solo per contesto); nessuna modifica di spec.

## Scope e risultato

Obiettivo 1: nessuna perdita silenziosa di eventi economici scartati dal validatore di riferimenti. Obiettivo 2: budget chiamate AI proporzionale alla segmentazione, limitato e idempotente. Non-scope: benchmark OCR, modelli live, catalogo (T20).

| Criterio | Esito |
|---|---|
| Anomalia strutturata per evento/campo scartato (codice, tipo evento, testo stampato, importo, pagina/segmento, fragment id, motivo) | PASS (test assembler) |
| Importo stampato non coperto da alcun evento accettato → `UncoveredAmount` | PASS; la logica prima non esisteva (solo `incomplete` sugli eventi scartati) |
| Qualsiasi anomalia forza copertura incompleta → `NeedsReview`, niente conferma normale; esposta solo al proprietario | PASS (test HTTP: `canConfirmNormally=false`, issue `IncompleteCoverage`, altro workspace 404) |
| Sconto con riferimento a frammento non valido: non contato, non perso | PASS |
| Scontrino valido → nessuna anomalia | PASS |
| PWA: elenco compatto anomalie con testo stampato, tema chiaro/scuro | PASS build/lint/typecheck; non verificato visivamente nel browser |
| Budget proporzionale, configurabile, validato, deterministico, mai alzato al retry | PASS |
| Oltre il cap: parte elaborata conservata, segmenti restanti → `BudgetExhaustedSegment` + review | PASS |
| 6 segmenti senza `BudgetExceeded`; oltre cap → anomalia; retry non alza il budget | PASS |

## Modifiche

**Contratto anomalia** (`ReceiptAnomaly` in `Ai/AiTypes.cs`, persistito in `ReviewJson.anomalies` della `ReceiptDraftExtraction`, nessuna tabella nuova): `code` (`DroppedEvent`, `DroppedField`, `UncoveredAmount`, `BudgetExhaustedSegment`), `eventKind` (tipo di evento o fatto; per campi opzionali `Item.Quantity|UnitPrice|VatRate`; `Segment`), `rawText` (testo stampato dei frammenti citati validi, altrimenti dei frammenti dei token citati; null se nulla è identificabile), `amountText` (token importo citato o ultimo importo stampato di quel testo), `pageIndex`, `segmentIndex`, `fragmentIds` (locali al segmento), `reason` (codice dell'assemblatore, mai testo del modello). Il testo stampato è privato dell'owner: esposto solo da `GET .../extraction` (già `Workspace`-scoped), mai loggato. I checkpoint legacy senza `anomalies` restano leggibili (campo opzionale).

**Assemblatore** (`ReceiptReferenceAssembler`): ogni evento scartato (riferimento non valido, token importo non valido/già usato/fuori dai frammenti, tipo non supportato, Tendered/Change duplicato), ogni fatto scartato (Total, Date, ecc.) e ogni campo opzionale di riga rifiutato (quantità, prezzo unitario, aliquota) produce un'anomalia; qualsiasi anomalia imposta `Coverage.Incomplete`. Prima i pagamenti/contanti scartati non rendevano incompleto lo scontrino: ora sì (requisito utente); il test sintetico T18 con pagamento Card che riusa il token del totale è stato separato (`withRejectedPayment`) e ora asserisce l'anomalia.
Copertura: un frammento con un importo (token `money` non nullo) non citato da alcun fatto/evento accettato né nominato da un'anomalia → `UncoveredAmount`. Esenzioni: importi uguali a totale stampato, pagamenti applicati, contanti o resto già accettati (righe che ripetono un importo regolato) e righe riconosciute come `Info`.
**Prompt/schema `receipt-interpret-v3`** (era v2; file schema rinominato): nuovo tipo evento `Info` (solo riferimenti) per righe informative con importo (subtotale, riepilogo IVA, punti, risparmio, totale ripetuto); senza questo riconoscimento esplicito ogni scontrino con riepilogo IVA darebbe `UncoveredAmount`.

**Budget** (`ReceiptExtractionBudget`, sezione `Extraction:Budget`: `CallsPerSegment`=2 [2..8, ≥ chiamate reali], `RepairReserve`=2 [0..16], `MaxCallsPerJob`=24 [≥ cps+reserve, ≤ 64]; validata all'avvio, `AddReceiptExtraction(configuration)`). Budget = `min(max, segmenti × cps + reserve)`, calcolato dallo stage (unico punto che conosce la segmentazione) e persistito in `processing.jobs.call_budget` da `ProcessingJobStore.FixCallBudgetAsync`: applicato solo con `Attempt == 1 && CallsUsed == 0`, quindi dopo la prima chiamata (retry, recovery) il valore è congelato e mai alzato; clamp a 64. Segmenti avviabili = tutti se rientrano nel cap, altrimenti `(max − reserve) / cps` (limitato dal budget persistito, quindi i job già in volo a 8 con 4 segmenti non regrediscono); i restanti ricevono osservazione `BudgetExceeded` (non checkpointata, deterministica) che il mapper traduce in `BudgetExhaustedSegment`; la parte elaborata è mantenuta. La riserva copre i retry transitori di un segmento.
**Migrazione `X1ExtractionAnomalies`** (SÌ, minima): solo il check `ck_processing_jobs_counters` (`call_budget BETWEEN 1 AND 8` → `1 AND 64`) e relativa riga dello snapshot. Da riconciliare con la migrazione di T20 al merge (stesso snapshot).
**OpenAPI/client**: `ReceiptReviewDetails.anomalies?` e schema `ReceiptAnomaly` (export da host Development di test, `servers.url` invariato); client rigenerato. PWA `receipt-detail`: sezione «Anomalie» con elenco (titolo, testo stampato, importo, motivo) e suggerimento di usare «Aggiungi riga»; etichetta `BudgetExceeded`; stile in `receipts.css` con variabili del tema.
Interfacce: `ReceiptReviewDetails`, `AiReceiptExtraction`, `AiReceiptWireExtraction` guadagnano un parametro opzionale finale `Anomalies` (compatibile con fixture esistenti).

## Test ed evidenze

| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `run-tests.ps1 -Filter ReceiptReferenceAssemblerTests\|ReceiptExtractionBudget\|ReceiptExtractionTests` | SDK 10.0.403, PostgreSQL 18.7 locale, DB isolato | 0 | 41/41 | include i 7 nuovi test assembler, 13 unit/store budget, 4 HTTP |
| `run-tests.ps1` suite completa | idem | 0 | 109/109 (prima 85) | provider fake e fixture sintetiche |
| `npm run api:generate` / `api:check` / `typecheck` / `lint` / `ng build` (src/frontend) | node locale | 0/0/0/0/0 | PASS | client coerente |
| `dotnet ef migrations add X1ExtractionAnomalies` (dll del tool da cache NuGet, da `%TEMP%` per via di `global.json` 10.0.404 vs SDK 10.0.403) | EF 10.0.15 | 0 | PASS | solo constraint |

Test HTTP aggiunti (`ReceiptExtractionTests`): anomalia sconto visibile solo all'owner e conferma normale bloccata; 6 segmenti (3 pagine) budget 14, 12 chiamate, nessun `BudgetExceeded`; 20 segmenti → budget 24, 11 elaborati, 9 anomalie `BudgetExhaustedSegment`, bozza `NeedsReview`; retry di un segmento transitorio termina in 14/14 al secondo tentativo. `ReceiptExtractionBudgetStoreTests`: budget fissato prima della prima chiamata, congelato dopo e al tentativo 2.
Non eseguiti: modelli Sparky live e benchmark (vietati), verifica visiva PWA in browser, smoke Compose, CI remota.

## Blocchi/rischi

- Il nuovo vincolo di copertura dipende dal modello: Qwen deve citare le righe informative come `Info` (prompt v3). Non validato live: in caso contrario scontrini con riepilogo IVA mostrano anomalie `UncoveredAmount` (falsi positivi in revisione, non perdite). Da verificare nel prossimo smoke live; l'esenzione per importi uguali a totale/pagamenti riduce il rumore ma non lo elimina.
- Un pagamento scartato ora rende incompleta la copertura (conferma normale bloccata, attestazione possibile): comportamento voluto, più severo di T18.
- Le anomalie contengono testo stampato privato nel `ReviewJson` (stesso livello di sensibilità dei frammenti già salvati).
- Budget: le chiamate reali per segmento sono 2; `CallsPerSegment` > 2 solo consuma più riserva. `RepairReserve` oggi serve solo ai retry transitori (nessun crop mirato implementato).
- Conflitto atteso al merge: snapshot/migrazione EF con T20; `AGENTS.md`/board non toccati.

## Ripresa

Coordinatore: verificare il diff, integrare in `dev` rinumerando/riconciliando la migrazione con T20, aggiornare TASKBOARD e LATEST. Prossimo passo suggerito: uno smoke live (autorizzato) su uno scontrino lungo e uno con riepilogo IVA per misurare falsi positivi `UncoveredAmount` e l'uso di `Info`. NON rifare: benchmark OCR, modifiche a T18. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.
