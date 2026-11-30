# Handoff M2 / regressione smoke Compose dopo T14 / subagente

- Timestamp UTC 2026-11-30.
- Parent M2, incarico diretto del coordinatore per ripristinare lo smoke CI. [T14](../execution/tasks/M2.md#t14)
- Destinazione `docs/handoffs/20261130-T14-compose-regression.md` nel commit sul worktree del coordinatore.
- Lock su `tests/smoke`, sulla fixture usata dallo smoke e sul paragrafo smoke in `deploy/local/README.md`. Preso il 2026-11-30 e rilasciato con la consegna.
- Autore `compose_fix`, subagente. Modello ed effort effettivi non esposti. Metriche non disponibili. Nessuna escalation o delega.
- Worktree `C:/source/repos/babbubba/bBasket-dev`, branch `dev`, HEAD iniziale `dd36930`. HEAD di consegna nel commit di questo handoff.
- T11/T13/T14, R-04/R-08/R-11. G1 già accettato. Eccezione fake/manuale M2 in vigore, G0b bloccato.
- Stato proposto REVIEW per verifica CI sul commit integrato.
- Baseline 3.4. [Handoff T11](20261130-T11-compose.md) · [Handoff T13](20261130-T13-receipts.md) · [Handoff T14](20261130-T14-extractor.md)

## Scope e risultato

La fixture SQL M1 creava un job senza immagini. Dopo T14 il worker richiede un derivato immagine e la CI riportava `Failed|1|NeedsReview|2`. Lo smoke usa lo stesso stage autenticato per completare un upload sintetico e leggere l'esito di job, bozza ed estrazione. L'overlay Compose fissa `Ai__Mode: Fake` anche durante il riavvio API. La gestione del trigger mancante conserva una prova dedicata nel test di integrazione T13, che rimuove il trigger e avvia la riconciliazione.

## Modifiche

- `tests/smoke/Invoke-ComposeSmoke.ps1` carica l'overlay fake preservando le verifiche SQL su migrazioni e permessi DDL. Rimosse la fixture `tests/integration/database/t11-stub.sql` e la relativa verifica SQL dell'esito.
- `tests/smoke/compose-http.mjs` completa l'upload con hash, ETag, CSRF e chiave idempotenza. Controlla job riuscito al primo tentativo, un avanzamento della bozza a `NeedsReview`, copertura incompleta persistita per la stessa versione e isolamento A/B di job ed estrazione.
- `deploy/local/README.md` descrive il nuovo percorso dello smoke. Il workflow CI invoca lo stesso entry point.

## Test ed evidenze

| Comando | Ambiente | Exit code | Esito |
|---|---|---:|---|
| `node --check tests/smoke/compose-http.mjs` | Node 26.13.0 | 0 | PASS |
| `git diff --check` | Git for Windows | 0 | PASS |
| `./tests/smoke/Invoke-ComposeSmoke.ps1 -Port 58445` | Windows, Docker 29.9.2, Compose 5.6.1, Node 26.13.0, PostgreSQL 18.7 | 0 | PASS build, migrazioni e DDL negato al ruolo runtime, sessione e originale dopo il riavvio API, job fake e revisione isolata, teardown di rete e volumi |

La suite backend rimane nel workflow CI. Live Sparky non eseguito, vincolato da G0b/T18.

## Blocchi e ripresa

Il coordinatore verifica il commit, lo pubblica su `dev` e controlla entrambi i job CI. I gate rimangono di competenza del coordinatore, insieme a TASKBOARD e LATEST.
