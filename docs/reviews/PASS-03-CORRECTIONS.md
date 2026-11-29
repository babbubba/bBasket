# bBasket — passata 3: registro correzioni

Baseline 3.1-draft. Committente ha approvato esplicitamente C-01, C-02, C-03, C-04 il 2026-11-29 e chiesto di sistemare tutta la documentazione. Gli altri findings sono recepiti come scelte progettuali/proposte coerenti, non approvazioni hardware o rilascio. [Audit originale](PASS-02-AUDIT.md). Nessun codice, nessuna migrazione o prova runtime eseguita. La passata 4 resta obbligatoria. I riferimenti 01–08 sono [spec](../INDEX.md), Txx sono [backlog](../execution/BACKLOG.md); stato dei task nella [board](../execution/TASKBOARD.md).

| ID | Risposta documentale | Dove | Stato |
|---|---|---|---|
| C-01 | Autenticazione privata reale, principal→workspace/role e test HTTP A/B. | 02,03,07,08; ADR-10; T03/T04/T08/T34 | Direzione approvata; specifica aggiornata, implementazione da verificare |
| C-02 | Receipt identity, workingDraftId/publishedRevisionId separati, snapshot immutabili, line identity/lineage. | 03,04,07; ADR-09; T07/T16/T17 | Direzione approvata; specifica aggiornata, implementazione da verificare |
| C-03 | Raw fragments distinti dal ledger, Counted/IncludedInOther/Unknown, source uniqueness e decimal. | 03,04,05,06; ADR-12; T15/T16/T27 | Direzione approvata; specifica aggiornata, implementazione da verificare |
| C-04 | Proposte private, mapping canonico, bundle approval, pending/withdrawn, scoped relink/revision e re-evaluation idempotente. | 03,04,06,07; ADR-11; T24/T28/T29 | Direzione approvata; specifica aggiornata, implementazione da verificare |
| H-01 | G0a/G0b separati, eccezione fake/manuale esplicita, live obbligatorio per G2/G6. | README/AGENTS/02/08/WORKFLOW/board; T02–04 | Correzione documentale/proposta; review 4 pending |
| H-02 | Vertical slice M2 personale con unknown e pending source; full routing M3, mercato M4. | 04/05/08; T16/T18/T25/T26 | Correzione documentale/proposta; review 4 pending |
| H-03 | RetailerProductCode scoped distinto da GTIN, composite FK, snapshot merchant. | 03; T19/T20/T21 | Correzione documentale/proposta; review 4 pending |
| H-04 | Discriminante sufficiente, conflict review, format unknown, policy version, correzione rapida. | 03/05; T21/T25 | Correzione documentale/proposta; review 4 pending |
| H-05 | Duplicate decision KeepBoth/MergePages/DiscardDuplicate, idempotency scope/payload hash, privacy. | 04/07; T13/T17 | Correzione documentale/proposta; review 4 pending |
| H-06 | Semantic mapping e schema versionati, decimal strings, enum/nullable/evidence/coverage, schema per feature. | 03/05/07; T04/T12/T14/T31 | Correzione documentale/proposta; review 4 pending |
| H-07 | Tiling/page transform, overlap evidence, bounded resource budget, partial flag. | 02/04/05; T02/T09/T14 | Correzione documentale/proposta; review 4 pending |
| H-08 | Decimal strings, server-side math, EUR cent, precisione e rounding M0, test locale/overflow. | 03/04/05/07; T04/T15 | Correzione documentale/proposta; review 4 pending |
| H-09 | Printed/list/realized/comparable separati, attribution status, no prezzo ambiguo. | 06/03; T27/T28 | Correzione documentale/proposta; review 4 pending |
| H-10 | Typed base, numeratore/denominatore, quantità vendita, snapshot e derivation version. | 03/06; T27 | Correzione documentale/proposta; review 4 pending |
| H-11 | Autorizzazione per tipo, source private, allowlisted global DTO e revoca. | 02/03/06/07; T24/T28/T34 | Correzione documentale/proposta; review 4 pending |
| H-12 | Private pending reuse, bundle approve, bulk preview, esplicito ruolo curatore. | 03/07; T24/T26 | Correzione documentale/proposta; review 4 pending |
| H-13 | Staging lifecycle, resource commands, ETag/412 vs conflict/409, OpenAPI freeze per feature. | 07/04; T04/T13/T16 | Correzione documentale/proposta; review 4 pending |
| H-14 | NutritionBasis, values per basis/qualifier, bound/unit, private evidence/version/revocation. | 03/05/06; T30–32 | Correzione documentale/proposta; review 4 pending |
| H-15 | Private original, EXIF-redacted derived, raw off/TTL, authorized download, void vs explicit purge policy. | 02/03/06; T09/T34 | Correzione documentale/proposta; review 4 pending |
| H-16 | Pre-register pilot split/metrics, per-stage smoke, A/B fair lookup, frozen holdout, optional C. | 05/08; T02/T22/T23/T33 | Correzione documentale/proposta; review 4 pending |
| M-01 | T15 e T23 parallelizzabili dopo contract freeze, G4/G5 indipendenti. | BACKLOG/tasks/M2,M3,M4,M5; 08 | Correzione documentale/proposta; review 4 pending |
| M-02 | Rigenerare trace dai task, verificare staticamente. | TRACEABILITY/board/task files | Correzione documentale/proposta; review 4 pending |
| M-03 | Indice breve, file milestone/anchor, task packet e active locks. | INDEX/BACKLOG/tasks/M0–M6/TASK-PACKET | Correzione documentale/proposta; review 4 pending |
| M-04 | Manual con/senza foto, retry con diff, preservare edit, same validator. | 04/07; T13/T17 | Correzione documentale/proposta; review 4 pending |
| M-05 | Single worker + lease/fencing, persisted budget, typed partial result. | 02/05; T10/T12 | Correzione documentale/proposta; review 4 pending |
| M-06 | Gate live effettivo, modello/settings/capacity sanitizzati, no cloud fallback. | 05/08; T02 (proof pending) | Procedura definita, gate live pending |
| M-07 | Seed minimo italiano versionato, canonical names, unknown proposal, curated merge. | 03; T20/T23 | Correzione documentale/proposta; review 4 pending |
| M-08 | Totali due/count per periodo/negozio/valuta e pagamenti separati; no budget. | 01/06/07; T29 | Correzione documentale/proposta; review 4 pending |
| M-09 | Real device auth/upload/download, CORS allowlist, secure token/cookie, HTTPS. | 02/07; T03/T35 (proof pending) | Procedura definita, gate live pending |
| M-10 | Explicit PASS/FAIL/BLOCKED, no mandatory/security waiver, stage eval. | 08/WORKFLOW; T33/T36 | Correzione documentale/proposta; review 4 pending |
| M-11 | Printed local date/time nullable where permitted, technical UTC separate, EUR only explicit, market valid store/date. | 03/04/06; ADR-12 | Correzione documentale/proposta; review 4 pending |
| M-12 | Freeze invariants, additive migrations, single owner, application orchestration. | 02/03; T04/T07 | Correzione documentale/proposta; review 4 pending |
| M-13 | Active sessions/paths/timestamps, transfer and rescue record, board unique writer. | WORKFLOW/BOARD/TASK-PACKET/TEMPLATE | Correzione documentale/proposta; review 4 pending |
| M-14 | Future checklist only: auth/privacy/cost/abuse/store/restore/licensing. | 01/ADR-18; deferred | Checklist futura, fuori scope |
| L-01 | Glossario canonico EN code/IT UI. | GLOSSARY/INDEX | Correzione documentale/proposta; review 4 pending |
| L-02 | Task anchors e status/date/owner/evidence per nuove ADR; version links in M0. | INDEX/BACKLOG/ADR (version links and owners M0) | Correzione documentale/proposta; review 4 pending |
| L-03 | Versione 3.1-draft, link audit/corrections, passata 4 pending. | README/INDEX/LATEST/BOARD/reviews | Correzione documentale/proposta; review 4 pending |

## Delta funzionale
- C-01: autenticazione reale privata, account pre-provisionati e mapping server-side, curator distinto; meccanismo ASP.NET standard da selezionare e testare M0. VPN non identità.
- C-02: documento attivo e working draft indipendenti; revisioni/line versions immutabili, lineage, publish atomico; storico non sparisce durante reprocess.
- C-03: ledger canonico counted/included/unknown e raw printed fragments; no doppio conteggio, decimal strings, rounding/scale da validare M0.
- C-04: contributi autorizzati e source privata, bundle approvazione, mapping canonico, pending→published→withdrawn, relink esplicito e nuova revisione; nessun broad update tra tenant.
- Global catalog/market resta requisito; no catalog owner WorkspaceId. Prezzi personali privati. Tutte le altre slice escluse.
- Backlog diviso M0–M6, 36 ID invariati, trace ricostruita, board con active locks, task packet e handoff transfer. G0a/G0b (8 checkpoint, 7 milestone), G4/G5 paralleli. Effort ricalcolato 64–127 ore, da ricalibrare M0; non benchmark.
- G0a decide toolchain/identity/schema, G0b prove Sparky/Android. Non dichiarare G2/G6 pass senza live. Fake/manuale soltanto su autorizzazione esplicita.

## Decisioni e limiti residui
M0: versioni SDK/framework/Android, modello vision/protocollo/licenza e capacity, accesso autorizzato hardware, modalità autenticazione web/mobile, retention/purge, policy contribuzione e revoca, scala/rounding/limiti, semantic API/JSON Schema, dataset e soglie specialisti; test necessari. Specifica non approvata ancora per codice. Criteri proposti per passata 4: verifica link/anchors, R/T/board/dependencies, gate logic, auth/revision/ledger/contribution cross-spec, scope e handoff. Non introdurre funzionalità future o account pubblici.
