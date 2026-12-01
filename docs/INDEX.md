# Indice e routing del contesto

Avvio: AGENTS + INDEX + TASKBOARD + LATEST. Poi leggere soltanto i documenti del task, i contratti confinanti e gli handoff dei predecessori. Cercare con rg per ID R-xx/Txx/Gx. Non caricare tutta la cronologia.

| Documento | Caricare quando |
|---|---|
| [01-scope](spec/01-scope.md) | scope e requisiti R-01…R-14 |
| [02-architecture](spec/02-architecture.md) | setup, storage, worker, tenancy, deploy |
| [03-domain](spec/03-domain.md) | schema, catalogo globale, alias, revisioni |
| [04-receipts](spec/04-receipts.md) | upload, parsing, riconciliazione, revisione |
| [05-ai-harness](spec/05-ai-harness.md) | provider, specialisti, contratti, eval |
| [06-prices-nutrition](spec/06-prices-nutrition.md) | prezzi, unità, nutrizione |
| [07-api-ui](spec/07-api-ui.md) | API, mobile, frontend |
| [08-quality-release](spec/08-quality-release.md) | test, gate, benchmark, rilascio |
| [09-reuse-and-dependencies](spec/09-reuse-and-dependencies.md) | Quartz, librerie candidate, licenze e policy vision-first |
| [DECISIONS](adr/DECISIONS.md) | ADR approvati e decisioni tecniche M0 (caricare solo pertinenti) |
| [WORKFLOW](execution/WORKFLOW.md) | collaborazione, context management |
| [AGENT-ROUTING](execution/AGENT-ROUTING.md) | coordinatore: modello/effort per task, escalation, bootstrap T01 |
| [TOKEN-OPTIMIZATION](execution/TOKEN-OPTIMIZATION.md) | T01 e attività pertinenti: CLI Windows, skill/plugin, log, hook, checkpoint |
| [BACKLOG](execution/BACKLOG.md) | indice T01–T36, stime e link ai 7 file per milestone |
| [OPENROUTER-INTEGRATION-PLAN](execution/OPENROUTER-INTEGRATION-PLAN.md) | epic OR01–OR08: provider OpenRouter opzionale, routing multiprovider, consumi/costi, dashboard e gate OR; leggere prima di implementare l'epic |
| [TASK-PACKET](execution/TASK-PACKET.md) | delega e lock di ownership |
| [Glossario](spec/GLOSSARY.md) | termini canonici e invarianti |
| [Audit passata 2](reviews/PASS-02-AUDIT.md) / [correzioni passata 3](reviews/PASS-03-CORRECTIONS.md) / [rapporto finale](reviews/PASS-04-FINAL.md) / [consolidamento 3.3](reviews/BASELINE-3.3.md) / [consolidamento 3.4](reviews/BASELINE-3.4.md) | storico non normativo, non caricare per task ordinari |
| [Consolidamento agentico](reviews/AGENTIC-EXECUTION.md) | storico operativo, non necessario per task ordinari |
| [TASKBOARD](execution/TASKBOARD.md) | stato operativo unico |
| [TRACEABILITY](execution/TRACEABILITY.md) | mappa R/T/G |
| [LATEST](handoffs/LATEST.md) | ripresa sessione |
| [TEMPLATE](handoffs/TEMPLATE.md) | handoff obbligatorio |
| [EVIDENCE](evidence/README.md) | prove e report sanitizzati |
| [Runbook operativo](runbooks/operations.md) | avvio/health, migrazioni, backup/restore/rollback, retention e purge, incidenti, rischi residui |

Precedenza: prompt/approvazioni definiscono autorizzazione; AGENTS definisce processo; scope e ADR vincoli; specifiche comportamento; backlog/test concretizzano; board/handoff descrivono stato e non modificano requisiti. Conflitti: bloccare task interessato, registrare ADR e richiedere decisione. Aggiornare le fonti coinvolte senza addendum contraddittori. Questa baseline sostituisce le bozze precedenti (non importarle come normative).
