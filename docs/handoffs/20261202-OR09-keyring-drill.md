# Handoff 20261202 / OR09-keyring-drill / subagent

- Timestamp UTC: 2026-12-02
- Parent session ID / task packet path: coordinatore (prompt operativo, nessun packet file)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261202-OR09-keyring-drill.md` nel worktree `bBasket-or-keyring`
- Active lock paths / claimed UTC: nessuno
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / claude-sonnet-5-5, Unknown
- Escalation (prior attempts, cause, next model) / delegation count: nessuna / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/or-keyring-drill`, 97fc842, commit di sola documentazione
- Assigned task, R IDs, gate, owner: OR09 drill key ring (chiave provider da pannello)
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate
- Handoff precedenti consultati: `20261202-OR09-provider-settings-backend.md` (sezione key ring), evidenza `20261202-OR-upgrade-drill.md`
- Spec/ADR e versione consultate: nessuna oltre le note sopra

## Scope e risultato
Drill del key ring su stack isolato `bbasket-orkr` (AI Fake + OpenRouter abilitato, chiave e URL sintetici, nessuna chiamata esterna). Evidenza completa: `docs/evidence/20261202-OR09-keyring-drill.md`.
- Salvataggio chiave via PUT, GET `hasApiKey=true`, `source=database`: PASS.
- Restart (Stop/Start): PASS (`apiKeyUnreadable=false`, nessuna eccezione crittografica nei log).
- Update orkr1->orkr2 (`-SkipPull`): PASS.
- Backup, `down --volumes`, Install con la stessa cartella privata, Restore: PASS, chiave decifrabile, stesso id di chiave.
- Controllo negativo (volume key ring svuotato): PASS come atteso: API avviata, `apiKeyUnreadable=true`, `hasApiKey=false`, nessun fallback alla chiave del deploy, warning esplicito nei log.
- Sparky con URL sintetico: NOT RUN, 409 `provider_not_applicable` perche' `Ai:Mode=Fake` (contratto, non difetto).
- Pulizia verificata (container, volumi, reti, immagini orkr).

## Modifiche
Solo documentazione: l'evidenza e questo handoff. Nessun cambio a script, compose o codice (nessun difetto che perda il key ring).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Install, account, PUT/GET, Stop/Start, Update, Backup, Restore, controllo negativo | Docker locale, stack `bbasket-orkr`, immagini del worktree, AI Fake | tutti 0 salvo Restore diretto dopo `down --volumes` (1, volumi mancanti, atteso) | PASS | `docs/evidence/20261202-OR09-keyring-drill.md` |
Live vs fake: tutto fake/sintetico, nessun traffico verso OpenRouter/Sparky.

## Blocchi/rischi
- Operativo: `Restore-BBasket.ps1` richiede volumi esistenti e non riporta indietro la cartella privata. Dopo la distruzione dello stack o su host nuovo: `Install-BBasket.ps1` con la cartella privata originale (PFX/password), poi Restore. Con PFX nuovo la chiave salvata diventa illeggibile (rilevata dal pannello, da re-inserire). Valutare una riga nel runbook (non fatta, fuori dal perimetro minimo).
- Ownership rilasciata; nessun conflitto.

## Ripresa
Prossimo passo: il coordinatore valuta la riga di runbook sopra e integra. Non rifare il drill. Non toccati TASKBOARD/LATEST. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified.
