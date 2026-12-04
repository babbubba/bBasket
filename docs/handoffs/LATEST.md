# Ultimo checkpoint — X4 in corso (issue #1), sessione chiusa a checkpoint B1

**X4 (IN_PROGRESS, 2026-12-02):** branch `feature/x4-stores-prices` (da `dev` `36009fa`, pushato, NON mergiato su dev). Ripresa: leggere [handoff coordinatore X4](20261202-X4-coordinator.md) → [packet con decisioni](20261202-X4-packet.md) → [B1](20261202-X4-B1-backend.md). Diagnosi [X4.01](20261202-X4.01-diagnosis.md) fatta (non ripetere): catalogo retailer vuoto → `UnknownChain`; «Prezzi osservati» solo mercato e catalog-first; nessun difetto di proiezione. Prossimo task: completare/verificare B1, poi B2.

---

# Checkpoint precedente — epic OR (OpenRouter): OR-G1 PASS, OpenRouter sperimentale

**Stato OR (2026-12-02):** OR-G1 PASS: upgrade drill su 6aa763e, regressione 629/629, smoke live Sparky post ADR-34 su 4b7440a PASS ([evidenza](../evidence/20261202-OR-sparky-regression-2.md), commit e07ab54). OR-G2, OR-G3, OR-G4 BLOCKED (OpenRouter live, serve chiave dedicata con limite di spesa e autorizzazione scritta); G6 PENDING. OpenRouter è funzionalità **sperimentale** fino alla chiusura di OR-G2/G3/G4 (avviso in [deploy/release/README.md](../../deploy/release/README.md)).

**Prossimi passi (autorizzati dal committente):** (1) release `v0.1.0-beta.1` prerelease privata sperimentale, gate aperti non bloccanti: G6 e OR-G2/G3/G4; (2) reinstallazione pulita dell'ambiente personale (autorizzata). OR08 live resta in attesa di chiave e autorizzazione di spesa.

**Epic OR — storico precedente:** ADR-34 e dashboard verificate, live bloccato.

**OR10 / issue #2 punti 1-2 (DONE candidate, 2026-12-02):** motivo del rifiuto OpenRouter nel log, codice `NoCompliantEndpoint` fino a ledger/job/UI, avviso ZDR non bloccante nel pannello ([handoff](20261202-OR10-issue2-error-reason.md)). Punto 3 (flag `data_collection`, ADR-35 + migrazione) pianificato per il 2026-12-03 04:30 Europe/Rome se X4 è su `dev`.

**Epic OR ([handoff coordinatore 2](20261202-OR-coordinator-2.md), [handoff coordinatore 1](20261202-OR-coordinator.md)):** OpenRouter è un provider opzionale per specialista, accanto a Sparky/Fake (ADR-33). Con ADR-34 provider URL e API key si configurano dal pannello admin (chiave cifrata con key ring, mai restituita in chiaro). Ledger `processing.ai_usage_calls`, budget locale, dashboard `/admin/ai/consumi` verificata in browser (totali riconciliati), OpenAPI usage tipizzato. Test backend 629/629 su 71faf9b, frontend api:check/typecheck/lint/build verdi, smoke offline `tests/smoke/live-openrouter` 10/10.

**Gate:** OR-G1 PENDING (smoke Sparky live da ripetere dopo ADR-34); OR-G2, OR-G3, OR-G4 BLOCKED. OR04 DONE, OR06 DONE, OR05 REVIEW (ricerca modelli non verificabile senza catalogo), OR08 BLOCKED, OR09 DONE. Ambiente personale NON aggiornato.

**Prossimi passi:** (1) ripetere smoke live Sparky sul dev attuale per OR-G1; (2) con chiave dedicata e autorizzazione scritta di spesa (modelli, MaxCalls, MaxSpendUsd): OR08 live sui 5 specialisti e pipeline mista; (3) aggiornamento ambiente personale previa autorizzazione (RUNBOOK-aggiornamento.md); (4) rimozione stack di test `bbasket-orui` con `docker compose -p bbasket-orui down --volumes`.

## Checkpoint precedente — X3 con correzioni dal collaudo, preview personale 0.1.0-preview.743eaf5

`dev` contiene X3 (merge `3535f01`) e le correzioni dal collaudo utente (merge `743eaf5`). G0a–G5 PASS; G6 PENDING.

**X3 follow-up (REVIEW, [handoff](20261202-X3-followup.md)):** pagina «Le mie proposte» leggibile (nome da `canonicalName`, marca/formato, filtri per stato, dettaglio a schede, link allo scontrino di origine via `evidenceReceiptId` e alla curatela); famiglie del form riga con `limit=100` (200 dava 422: famiglia mai proposta); campo Valuta con «Usa EUR» e motivi del blocco della conferma; riquadri: «x» isolato condivide lo slot della riga successiva e il raffinatore aggancia le righe regolari sopra le bande fuse (resto stimato). 471/471; smoke proposte e foto reale su Sparky PASS. Gli scontrini già estratti cambiano riquadri solo con «Rielabora immagini».

**X3 (REVIEW):** revisione scontrino e catalogazione ([handoff](20261201-X3-coordinator.md), [evidenza](../evidence/20261201-X3-review-catalog-live.md), [packet con cause](20261201-X3-packet.md)). Descrizione stampata senza coda economica (`line-text-v2`), identità `line-id-v1` indipendente da prezzo/IVA, `product-resolve-v4` con nome commerciale discriminante e variante, anomalie con stato calcolato (Open/ResolvedManual/ResolvedAuto/NeedsVerification) e `activeWarnings`, propagazione alle occorrenze equivalenti, stato e link della proposta sulla riga, `from-line` sulle occorrenze equivalenti, ricalcolo solo risoluzione (`POST .../resolution/recompute`, migrazione `X3ResolutionJobs`), pulsanti con testo bianco su `#c2410c` (5,18:1). 468/468; smoke live A–K PASS. Le proposte del collaudo personale erano salvate (Draft): mancava la loro visualizzazione sulla riga.

**X2 (REVIEW):** pipeline di acquisizione corretta e integrata ([handoff coordinatore](20261201-X2-coordinator.md), [evidenza live](../evidence/20261201-X2-integration-live.md)): trascrizione a sotto-tile + OTSL a celle (A2), interpretazione v5 con note/importi illeggibili/pagamenti/intestazione strutturata (B2), raffinatore box + resolver v3 a lotti da 10 (C2), budget 6 chiamate di risoluzione / tetto 30, fusione delle letture al taglio dei tile. Correzione pagamenti ([evidenza](../evidence/20261201-X2-payments-live.md)): metodo dall'etichetta stampata, dettaglio del footer accoppiato e non ricontato, difetto con pagamenti incompleti segnalato come quadratura non verificabile, nessun `UncitedRow` dopo il totale; 430/430, live R1/R2/R3/R5/R6 (R2 ora quadra). Residui: riga fantasma al taglio (R5), valuta non letta su DPiù (`MissingCurrency`), 2 `DroppedEvent` su R6.

**Fatto:** recupero Codex M4/M5 completo ([T28](20261201-T28-recovery.md), [T29](20261201-T29-recovery.md), [T31](20261201-T31-recovery.md), [T32 foto](20261201-T32-photo.md)); [G5 live](../evidence/20261201-G5-live-smoke.md) e [G4 live](../evidence/20261201-G4-live-smoke.md) con fix dallo smoke (`833b038`, `00fab86`, `fd19fff`); [T34 sicurezza/restore](20261201-T34-security.md) (334/334, rischi medium R1 ledger revoche, R2 purge manuale nel [runbook](../runbooks/operations.md)); [pacchetto release](20261201-release-packaging.md) (`.github/workflows/release.yml` su tag `v*` → GHCR `bbasket-api`/`bbasket-web` senza `latest`; `deploy/release/` compose a sole immagini, profilo VPS, script install/account/start/stop/status/logs/backup/update+rollback/restore, provati su stack usa e getta con AI fake).

**Aperto / prossimi passi**
1. T33 REVIEW ([evidenza](../evidence/20261201-T33-specialists.md)): difetto batch ProductResolver chiuso da X2 (v3, lotti da 10, validazione per elemento; token misurati nell'evidenza X2). Lo stack `bbasket-nutrition-live-4dad57ca` ha l'api ricreata con immagine `bbasket-t33-api:fix1` e dati sintetici T33.
2. Release `v0.1.0-beta.1`: dopo T33, tag su commit dev con CI verde, GitHub Release prerelease (note: funzioni, limiti, installazione da `deploy/release/README.md`), verificare workflow Release e rendere pubblici i pacchetti GHCR (nascono privati) o `docker login ghcr.io`.
3. Ambiente personale `bbasket-personal` **aggiornato** (non reinstallato) a `0.1.0-preview.743eaf5` con `Update-BBasket.ps1 -SkipPull` (immagini locali da worktree pulito su `743eaf5`): backup pre-aggiornamento verificato `%LOCALAPPDATA%\bBasket\backups-bbasket-personal\bbasket-personal-20261202-005231-v0.1.0-preview.048b4ad` (il precedente `...-20261201-230038-v0.1.0-preview.3f72c36` resta), nessuna nuova migrazione, login 200, ready 200; dati conservati (1 utente, 2 grant, 8 scontrini, 127 righe, 8 importi manuali, 70 proposte in 47 bundle). X3 → DONE dopo il collaudo utente.
4. Misura CPU/RAM a riposo e durante uno scontrino; VPS non deployata. Quartz concorrenza fissa a 1 (non configurabile), arm64 rinviato.
5. T03/T35: nessun dispositivo Android (`adb devices -l` vuoto). G6 bloccato su prova fisica.

**Ambienti Docker attivi:** `bbasket-x2-live-3761a0e` (smoke pagamenti X2, porta 58464, account sintetici, fermo), `bbasket-nutrition-live-4dad57ca` (smoke G4/G5/T33, porta 58463, account sintetici; spegnibile con `docker compose -p <nome> down`, volumi conservati), `bbasket-t18-live-27ff5f2c`, container DB di test `bbasket-*-verify-pg`, `bbasket-m3-pg`. `bbasket-local` fermo e preservato. Volumi `bbasket-nutrition-live-*` vecchi eliminabili solo con autorizzazione.

**Privati, fuori Git:** foto e kit `%LOCALAPPDATA%\bBasket\private\nutrition-20261201`, G4 `...\private\g4-20261201`, T34 `...\private\t34-20261201`. `receipt-result.json` non tracciato nel worktree `dev` contiene una trascrizione reale: mai committarlo. Checkpoint Codex `refs/checkpoints/recovery-20261201/*` solo locali, conservati fino a G6.

## Evidenza M3

M3 completato su `dev`: catalogo e tassonomia (T20), alias e retrieval (T21), resolver (T22), classificatore (T23), proposte, curatela, relink, merge e idempotenza (T24), orchestrazione specialisti (T25), UI catalogo, curatela, proposte e admin AI (T26), più il follow-up T18 X1 (anomalie consultabili, budget per segmento). G3 PASS con test A→B automatico e smoke live su Sparky (R1, R3, admin, UI 375 px chiaro/scuro). [Handoff coordinatore](20261201-M3-coordinator.md) · [Evidenza live](../evidence/20261201-G3-live-smoke.md) · [A→B](../evidence/20261201-G3-acceptance.md)

## Storico

T18 DONE e G2 PASS sul ramo `codex/t18-live`: trascrizione LFM con layout nativo, interpretazione Qwen per riferimenti, ricostruzione e validazione deterministiche in .NET. [Evidenza](../evidence/20261201-T18-live-two-stage.md) · [Handoff](20261201-T18-live-coordinator.md)
