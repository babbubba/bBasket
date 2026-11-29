# Latest handoff

Data: 2026-11-29. Baseline 3.4 consolidata: 12 decisioni funzionali integrate, Quartz e vision-first approvati, C-01…04 mantenute. [ADR](../adr/DECISIONS.md), [consolidamento](../reviews/BASELINE-3.4.md). Nessun codice, task 36 TODO, 8 gate PENDING, nessuna sessione/subagente attivo. Branch docs/slice-01-plan. main/dev/feature strategia approvata, nessun merge/creazione branch autorizzato da questa passata.

## Prossimo passo
Ricevere prompt operativo separato con permessi Git/hardware; partire da [T01](../execution/tasks/M0.md#t01). Leggere AGENTS, INDEX, TASKBOARD, LATEST e file task. Non riproporre decisioni funzionali né nuova review generale. M0 con sole verifiche tecniche e spike autorizzati; G0a tecnico nel perimetro approvato, G0b reale. Poi procedere per milestone, stop solo blocker reale/materiale o permesso mancante. G6 richiede accettazione finale.

## Vincoli e blocker
Locale Docker, AI remota Sparky (accesso e modello da verificare), ASP.NET Core Identity, catalogo/prezzi globali, opt-in prezzi automatico, originali senza TTL, UI light/dark, APK locale, admin AI modello per specialista. Test minimi risk-based e primo verticale M2, no A/B/C obbligatorio. No segreti/endpoint/foto nel repo. Android e versioni da verificare; fake/manuale solo eccezione autorizzata. No Slice 02.

Quartz.NET persistent store PostgreSQL, no custom lease queue; Qwen 3.5 vision candidato primario, schema JSON semantico comune e raw abbreviato, OCR CPU facoltativo solo se necessario. [Riutilizzo e dipendenze](../spec/09-reuse-and-dependencies.md). Nessuna nuova prova runtime.

Chiusura documentale: quattro dipendenze prioritarie fissate in ADR-31 e 09; T02/T09/T12 le adottano salvo incompatibilità dimostrata. Approvazione/merge e prompt operativo ancora distinti; nessun gate passato.
