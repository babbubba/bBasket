# bBasket

Applicazione sperimentale per acquisizione scontrini, catalogo commerciale globale, prezzi personali, osservatorio dei prezzi condiviso e valori nutrizionali. PWA (desktop e smartphone), Android APK in corso, iOS futuro. Uso esclusivamente privato con autenticazione reale; inferenza AI su endpoint privato (Sparky).

## Stato

Slice 01, baseline 3.4. M0–M5 completate, gate G0a–G5 PASS. M6: T34 (sicurezza e restore) DONE, T33 (smoke specialisti AI) in chiusura, T03/T35 (Android fisico) bloccati in attesa di un dispositivo; G6 PENDING. Stato aggiornato in [taskboard](docs/execution/TASKBOARD.md) e [ultimo handoff](docs/handoffs/LATEST.md).

## Installazione

- Da immagini Docker, senza compilare: [deploy/release/README.md](deploy/release/README.md) (installazione, primo account, avvio/arresto, stato, log, backup, aggiornamento con rollback, ripristino, smartphone, profilo VPS).
- Stack di sviluppo dai sorgenti: [deploy/local/README.md](deploy/local/README.md).
- Operazioni e incidenti: [runbook](docs/runbooks/operations.md).

## Sviluppo

Entrypoint per coding agent: [AGENTS.md](AGENTS.md) → [indice](docs/INDEX.md) → [taskboard](docs/execution/TASKBOARD.md) → [handoff](docs/handoffs/LATEST.md). Disciplina Git (unica linea di integrazione `dev`, branch temporanei, push incrementali con controllo di sicurezza): [WORKFLOW](docs/execution/WORKFLOW.md). Decisioni: [ADR](docs/adr/DECISIONS.md).
