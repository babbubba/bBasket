# Taskboard — stato operativo unico

Baseline iniziale: **nessuna implementazione autorizzata o verificata**. Documentazione in passata 1, non ancora approvata. Il coordinatore è unico writer. Stati TODO/READY/IN_PROGRESS/REVIEW/BLOCKED/DONE; READY solo con dipendenze/gate e autorizzazione; DONE dopo accettazione verificata. Non duplicare stato in altri file. Aggiornare data UTC, owner, session ID, evidenza e blocker; handoff link per ogni attività conclusa/interrotta. Variazioni del backlog tramite ADR/change control.

| Task | Milestone | Stato | Owner/session | Dipendenze | Evidenza/handoff | Blocco |
|---|---|---|---|---|---|---|
| T01 | M0 | TODO | — | — | — | autorizzazione non ricevuta |
| T02 | M0 | TODO | — | T01 | — | autorizzazione non ricevuta |
| T03 | M0 | TODO | — | T01 | — | autorizzazione non ricevuta |
| T04 | M0 | TODO | — | T01,T02,T03 | — | autorizzazione non ricevuta |
| T05 | M1 | TODO | — | T04 | — | autorizzazione non ricevuta |
| T06 | M1 | TODO | — | T04 | — | autorizzazione non ricevuta |
| T07 | M1 | TODO | — | T05 | — | autorizzazione non ricevuta |
| T08 | M1 | TODO | — | T05,T07 | — | autorizzazione non ricevuta |
| T09 | M1 | TODO | — | T05,T07,T08 | — | autorizzazione non ricevuta |
| T10 | M1 | TODO | — | T05,T07,T08 | — | autorizzazione non ricevuta |
| T11 | M1 | TODO | — | T05,T06,T07,T08,T09,T10 | — | autorizzazione non ricevuta |
| T12 | M2 | TODO | — | T11 | — | autorizzazione non ricevuta |
| T13 | M2 | TODO | — | T11 | — | autorizzazione non ricevuta |
| T14 | M2 | TODO | — | T12,T13 | — | autorizzazione non ricevuta |
| T15 | M2 | TODO | — | T13,T14 | — | autorizzazione non ricevuta |
| T16 | M2 | TODO | — | T13,T15 | — | autorizzazione non ricevuta |
| T17 | M2 | TODO | — | T06,T13,T15,T16 | — | autorizzazione non ricevuta |
| T18 | M2 | TODO | — | T14,T15,T16,T17 | — | autorizzazione non ricevuta |
| T19 | M3 | TODO | — | T18 | — | autorizzazione non ricevuta |
| T20 | M3 | TODO | — | T18 | — | autorizzazione non ricevuta |
| T21 | M3 | TODO | — | T19,T20 | — | autorizzazione non ricevuta |
| T22 | M3 | TODO | — | T12,T21 | — | autorizzazione non ricevuta |
| T23 | M3 | TODO | — | T20,T22 | — | autorizzazione non ricevuta |
| T24 | M3 | TODO | — | T19,T20,T21 | — | autorizzazione non ricevuta |
| T25 | M3 | TODO | — | T16,T21,T22,T23,T24 | — | autorizzazione non ricevuta |
| T26 | M3 | TODO | — | T17,T24,T25 | — | autorizzazione non ricevuta |
| T27 | M4 | TODO | — | T26 | — | autorizzazione non ricevuta |
| T28 | M4 | TODO | — | T16,T24,T27 | — | autorizzazione non ricevuta |
| T29 | M4 | TODO | — | T28 | — | autorizzazione non ricevuta |
| T30 | M5 | TODO | — | T26 | — | autorizzazione non ricevuta |
| T31 | M5 | TODO | — | T12,T30 | — | autorizzazione non ricevuta |
| T32 | M5 | TODO | — | T30,T31 | — | autorizzazione non ricevuta |
| T33 | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta |
| T34 | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta |
| T35 | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta |
| T36 | M6 | TODO | — | T33,T34,T35 | — | autorizzazione non ricevuta |

## Gate
| Gate | Stato | Evidenze/decisione |
|---|---|---|
| G0 | PENDING | — |
| G1 | PENDING | — |
| G2 | PENDING | — |
| G3 | PENDING | — |
| G4 | PENDING | — |
| G5 | PENDING | — |
| G6 | PENDING | — |

## Registro decisioni/impedimenti
- DRAFT-01: revisione documentale passate 2–4 non eseguita; nessun task applicativo avviato.
- M0: verificare accesso autorizzato hardware, versioni, dispositivo e fixture; non riportare segreti.

