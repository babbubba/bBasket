# Ultimo checkpoint — X2 + correzione pagamenti + redesign UI su dev, preview personale 0.1.0-preview.3f72c36

`dev` = `origin/dev` = `3f72c36` (merge pagamenti X2 sopra il redesign UI `1d8bdc8`), CI verde su `3f72c36`. G0a–G5 PASS; G6 PENDING.

**X2 (REVIEW):** pipeline di acquisizione corretta e integrata ([handoff coordinatore](20261201-X2-coordinator.md), [evidenza live](../evidence/20261201-X2-integration-live.md)): trascrizione a sotto-tile + OTSL a celle (A2), interpretazione v5 con note/importi illeggibili/pagamenti/intestazione strutturata (B2), raffinatore box + resolver v3 a lotti da 10 (C2), budget 6 chiamate di risoluzione / tetto 30, fusione delle letture al taglio dei tile. Correzione pagamenti ([evidenza](../evidence/20261201-X2-payments-live.md)): metodo dall'etichetta stampata, dettaglio del footer accoppiato e non ricontato, difetto con pagamenti incompleti segnalato come quadratura non verificabile, nessun `UncitedRow` dopo il totale; 430/430, live R1/R2/R3/R5/R6 (R2 ora quadra). Residui: riga fantasma al taglio (R5), valuta non letta su DPiù (`MissingCurrency`), 2 `DroppedEvent` su R6.

**Fatto:** recupero Codex M4/M5 completo ([T28](20261201-T28-recovery.md), [T29](20261201-T29-recovery.md), [T31](20261201-T31-recovery.md), [T32 foto](20261201-T32-photo.md)); [G5 live](../evidence/20261201-G5-live-smoke.md) e [G4 live](../evidence/20261201-G4-live-smoke.md) con fix dallo smoke (`833b038`, `00fab86`, `fd19fff`); [T34 sicurezza/restore](20261201-T34-security.md) (334/334, rischi medium R1 ledger revoche, R2 purge manuale nel [runbook](../runbooks/operations.md)); [pacchetto release](20261201-release-packaging.md) (`.github/workflows/release.yml` su tag `v*` → GHCR `bbasket-api`/`bbasket-web` senza `latest`; `deploy/release/` compose a sole immagini, profilo VPS, script install/account/start/stop/status/logs/backup/update+rollback/restore, provati su stack usa e getta con AI fake).

**Aperto / prossimi passi**
1. T33 REVIEW ([evidenza](../evidence/20261201-T33-specialists.md)): difetto batch ProductResolver chiuso da X2 (v3, lotti da 10, validazione per elemento; token misurati nell'evidenza X2). Lo stack `bbasket-nutrition-live-4dad57ca` ha l'api ricreata con immagine `bbasket-t33-api:fix1` e dati sintetici T33.
2. Release `v0.1.0-beta.1`: dopo T33, tag su commit dev con CI verde, GitHub Release prerelease (note: funzioni, limiti, installazione da `deploy/release/README.md`), verificare workflow Release e rendere pubblici i pacchetti GHCR (nascono privati) o `docker login ghcr.io`.
3. Ambiente personale `bbasket-personal` **reinstallato da zero** (autorizzato dall'utente, nessun dato conservato): immagini locali `ghcr.io/babbubba/bbasket-{api,web}:0.1.0-preview.3f72c36` costruite da `3f72c36` (reinstallato di nuovo da zero), database/file/chiavi nuovi, segreti, certificati TLS e profilo Sparky `%LOCALAPPDATA%\bBasket\personal-ai` conservati; https://192.168.1.11:8543, readiness 200. Serve un nuovo account (`New-BBasketAccount.ps1`, password chiesta all'utente) e la scelta dei modelli per specialista nel pannello admin AI. Ambiente di collaudo finché la release ufficiale non lo sostituisce.
4. Misura CPU/RAM a riposo e durante uno scontrino; VPS non deployata. Quartz concorrenza fissa a 1 (non configurabile), arm64 rinviato.
5. T03/T35: nessun dispositivo Android (`adb devices -l` vuoto). G6 bloccato su prova fisica.

**Ambienti Docker attivi:** `bbasket-x2-live-3761a0e` (smoke pagamenti X2, porta 58464, account sintetici, fermo), `bbasket-nutrition-live-4dad57ca` (smoke G4/G5/T33, porta 58463, account sintetici; spegnibile con `docker compose -p <nome> down`, volumi conservati), `bbasket-t18-live-27ff5f2c`, container DB di test `bbasket-*-verify-pg`, `bbasket-m3-pg`. `bbasket-local` fermo e preservato. Volumi `bbasket-nutrition-live-*` vecchi eliminabili solo con autorizzazione.

**Privati, fuori Git:** foto e kit `%LOCALAPPDATA%\bBasket\private\nutrition-20261201`, G4 `...\private\g4-20261201`, T34 `...\private\t34-20261201`. `receipt-result.json` non tracciato nel worktree `dev` contiene una trascrizione reale: mai committarlo. Checkpoint Codex `refs/checkpoints/recovery-20261201/*` solo locali, conservati fino a G6.

## Evidenza M3

M3 completato su `dev`: catalogo e tassonomia (T20), alias e retrieval (T21), resolver (T22), classificatore (T23), proposte, curatela, relink, merge e idempotenza (T24), orchestrazione specialisti (T25), UI catalogo, curatela, proposte e admin AI (T26), più il follow-up T18 X1 (anomalie consultabili, budget per segmento). G3 PASS con test A→B automatico e smoke live su Sparky (R1, R3, admin, UI 375 px chiaro/scuro). [Handoff coordinatore](20261201-M3-coordinator.md) · [Evidenza live](../evidence/20261201-G3-live-smoke.md) · [A→B](../evidence/20261201-G3-acceptance.md)

## Storico

T18 DONE e G2 PASS sul ramo `codex/t18-live`: trascrizione LFM con layout nativo, interpretazione Qwen per riferimenti, ricostruzione e validazione deterministiche in .NET. [Evidenza](../evidence/20261201-T18-live-two-stage.md) · [Handoff](20261201-T18-live-coordinator.md)
