# Coding workflow — agent principale e subagenti

## Principi e session lifecycle
Il prompt operativo è separato. Prima di codice produttivo: approvazione del piano e G0. Le passate documentali non sono sessioni implementative. Il coordinatore mantiene stato e integra, non delega la responsabilità finale.
1. START: leggere AGENTS, INDEX, TASKBOARD, LATEST; git status/branch/HEAD; identificare autorizzazione, gate, task ready e blockers. Verificare che gli ultimi handoff concordino col repository.
2. PLAN: scegliere task piccoli verificabili, stimare e assegnare owner; aggiornare TASKBOARD. Annotare scope/non-scope, paths, prerequisites, test commands, evidence e limiti. Se un task richiede nuovo schema/contratto, allinearlo prima di parallelizzare.
3. EXECUTE: test first ove pratico, implementazione minimale, review diff, test mirati; non modificare file altrui. Subagenti non scrivono board/LATEST. Ogni subagente è vincolato a AGENTS e al suo task packet.
4. INTEGRATE: coordinatore legge handoff, verifica diff/branch e dipendenze, riesegue test d'integrazione; risolve conflitti senza scartare lavori. Segna REVIEW poi DONE solo con evidenza. Blocchi espliciti.
5. CLOSE: handoff per tutti, board e LATEST aggiornati, git status, file/evidenze, next task e approvazioni mancanti. Anche stop anticipato richiede handoff. Nessun commit/push non autorizzato.

## Task packet per subagente
ID task e sessione, obiettivo, R IDs, gate, scope/non-scope, spec/ADR da leggere (path+sezioni), input e contratti congelati, ownership di directory/file, dipendenze e branch/worktree, comandi test e acceptance, budget/stop conditions, percorso handoff univoco. Vietato assegnare due writer allo stesso file/migration/API contract; se conflitto, serializzare. Usare worktree separati se tool e autorizzazione consentono, altrimenti task seriali; non dare per scontata la disponibilità subagent/worktree. Subagente segnala modifica necessaria fuori ownership al coordinatore, non la esegue. In task paralleli uno solo possiede migration, OpenAPI, shared types e config; lock esplicito sul board.
Ruoli possibili: architecture/domain, backend/DB, AI specialist implementation, frontend, QA/security, DevOps; non sono i quattro specialisti runtime. Reviewer indipendente quando possibile; se solo agent principale, effettuare seconda passata separata con checklist e dichiararlo.

## Context budget e ripresa
Core sempre breve: AGENTS/INDEX/board/LATEST. Search per R/T/G/ADR e path; leggere solo spec necessaria, code symbol e test. Non copiare documenti interi nei prompt dei subagenti; task packet contiene puntatori e contratti minimi. Conservare output lunghi in evidence sanitizzata e linkare summary, non incollarli in LATEST. Prima di compaction/context pressure scrivere checkpoint/handoff con decisioni e invarianti, file/linea, commands e next step. Proseguire in nuova sessione da board e commit, non dalla memoria della chat. Handoff per subagente anche se termina senza modifiche, fallisce o viene cancellato; se stop non controllabile, coordinatore scrive rescue handoff marcato incompleto e verifica workspace.
Nomi: docs/handoffs/YYYYMMDD-HHMMZ-SESSION-Txx-role.md; evitare collisioni (suffix id). LATEST massimo una pagina, link all'ultimo handoff del coordinatore e ai subagent handoff pertinenti. Archiviare, non riscrivere la storia.

## Gate e change control
TODO→READY→IN_PROGRESS→REVIEW→DONE; BLOCKED può tornare READY dopo rimozione blocker. Solo coordinatore muta board. DONE richiede acceptance e prove, non un report verbale. Gate verifica tutte le dipendenze e regression, evidence e approvazione quando richiesta. Quando fallisce un test non ignorarlo, distinguere regressione/ambiente, registrare exit code. Non inventare esecuzione su Sparky/Android. Prima di cambiare requisito: ADR con alternative/impact e decisione approvata, aggiornare spec/backlog/trace. Nessun nuovo scope senza permesso.
## Git e qualità
Non eseguire reset/clean/force push o cancellare modifiche altrui. Commit piccoli e coerenti con task ID solo se autorizzati; review diff e secret scan. Fixture reali/output e configurazioni private fuori repo pubblico; evidenze sintetiche/redatte. CI non chiama private endpoint. Se non autorizzato a commit, indicare diff e file non committati nel handoff. Non fare release/deploy pubblico. Definition of Done in spec 08.

