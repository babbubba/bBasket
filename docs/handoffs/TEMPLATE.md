# Handoff <session-id> / <task-id> / <role>

- Timestamp UTC:
- Parent session ID / task packet path:
- Handoff file destination and transfer to coordinator (source + canonical path):
- Active lock paths / claimed UTC:
- Autore/role (coordinator/subagent):
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason:
- Escalation (prior attempts, cause, next model) / delegation count:
- Usage metrics if exposed (input/cached/output/reasoning tokens, credits, compactions; distinguish parent vs children and avoid double counting); otherwise NOT AVAILABLE:
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff):
- Assigned task, R IDs, gate, owner:
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE):
- Handoff precedenti consultati:
- Spec/ADR e versione consultate:

## Scope e risultato
Obiettivo e non-scope; lavoro completato (fatti verificati), incompleto, non tentato. Criteri acceptance uno per uno con PASS/FAIL/NOT RUN e riferimento a prova.

## Modifiche
File/linea o symbol, migrazioni/API/schema, decisioni e impatto. Commit SHAs o git diff --stat/status; nessun segreto. Contratti modificati e consumer da aggiornare.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| | | | NOT RUN | |
Test non eseguiti e motivo. Live vs fake dichiarato. Nessuna prova inventata.

## Blocchi/rischi
Errori effettivi, workaround autorizzato, debito e limiti, richiesta approvazione. Ownership rilasciata o file ancora occupati; coordinatore conferma ricezione del file dal worktree. Conflitti con altri task.

## Ripresa
Prossimo passo atomico (path, command, task), dipendenze/gate, dati necessari non sensibili; cosa NON rifare. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. Il coordinatore aggiorna board/LATEST; subagente non li modifica. 

