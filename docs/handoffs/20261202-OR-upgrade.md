# Handoff 20261202 / OR-upgrade / subagent

- Timestamp UTC: 2026-12-02
- Parent session ID / task packet path: coordinatore, prompt operativo "drill aggiornamento in-place OR" (nessun task packet file)
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261202-OR-upgrade.md nel worktree bBasket-or-upgrade
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / claude-sonnet-5-5
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): C:\source\repos\babbubba\bBasket-or-upgrade, feature/or-upgrade, start d39764a, end vedi commit
- Assigned task, R IDs, gate, owner: drill di aggiornamento in-place verso la versione OR, runbook; nessun gate
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate
- Handoff precedenti consultati: non letti (task di deploy mirato)
- Spec/ADR e versione consultate: AGENTS.md, deploy/release/README.md e script, tests/smoke/Invoke-RestoreDrill.ps1

## Scope e risultato
Obiettivo: procedura di aggiornamento in-place che preservi DB, scontrini/immagini, account, catalogo, config AI, segreti e certificati; drill su stack isolato `bbasket-orupg` (prefisso unico), senza toccare `bbasket-personal-*`. Non-scope: aggiornamento reale dell'ambiente personale, live AI.
- Versione personale rilevata: api 0.1.0-preview.743eaf5, web 0.1.0-preview.2229267, postgres 18.7.
- Migrazioni nuove: solo `20261202042759_OrAiUsageLedger` (CreateTable x2 + 5 indici), additiva; script idempotente generato.
- Drill: install 743eaf5 -> seed (3 account, scontrini, originale, config AI) -> `Update-BBasket.ps1` exit 0 -> dati/segreti/volumi identici; rollback automatico (exit 1, ripristino verificato); rollback manuale `Restore-BBasket.ps1` pre-OR (exit 0, identico alla baseline); riaggiornamento dopo rollback exit 0; pull fallito = nessuna modifica. PASS su tutti.
- Difetti negli script: nessuno, script invariati.
- Pulizia verificata: nessun container/volume/rete `orupg`; personal invariato.

## Modifiche
- Nuovo `deploy/release/RUNBOOK-aggiornamento.md` (checklist pre-check, backup, update, verifica, rollback).
- `deploy/release/README.md` sez. 5: nota `-SkipPull` e link al runbook.
- Nuovo `docs/evidence/20261202-OR-upgrade-drill.md`; questo handoff. Nessun segreto; nessun cambio a codice, contratti o schema.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Install/Update/Restore/Backup release scripts, drill completo (15 passi) | Docker locale, AI Fake, dati sintetici | 0/1(atteso)/0 | PASS | docs/evidence/20261202-OR-upgrade-drill.md |
| `restore-drill.mjs verify` dopo update, dopo auto-rollback, dopo restore | idem | 0 | PASS | idem |
| `dotnet ef migrations script ... --idempotent` | sdk container | 0 | PASS | idem |
Test non eseguiti: aggiornamento dell'installazione reale (vietato), AI live, profilo Vps.

## Blocchi/rischi
- L'install personale è stata avviata a mano con compose diverso dal bundle (override web fuori repo): prima dell'update controllare `BBASKET_COMPOSE_OVERRIDES` in `bbasket.env` (runbook, pre-check 2).
- Immagini d39764a presenti solo nel Docker locale: usare `-SkipPull`.
- Rollback perde i dati creati dopo il backup. Nessuna ownership occupata.

## Ripresa
Prossimo passo: il coordinatore/utente esegue il runbook sull'ambiente personale (pre-check, `Update-BBasket.ps1 -Version 0.1.0-preview.d39764a -SkipPull`). Non rifare il drill. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. TASKBOARD/LATEST non toccati.
