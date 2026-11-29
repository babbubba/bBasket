# Taskboard — stato operativo unico

Baseline 3.4 consolidata; decisioni funzionali approvate, prompt operativo M0 pendente. Nessuna implementazione avviata. Coordinatore unico writer. Stati TODO/READY/IN_PROGRESS/REVIEW/BLOCKED/DONE; READY solo autorizzazione+dipendenze+gate, DONE dopo evidenza. G0a/G0b separati, M1 richiede G0a+G0b PASS; eccezione esplicita dopo G0a consente fake/manuale M1/M2, stop prima di G2; G4/G5 indipendenti dopo G3. [Backlog](BACKLOG.md).

| Task | Milestone | Stato | Owner/session | Dipendenze | Evidenza/handoff | Blocco | Updated UTC | Model/effort effettivi |
|---|---|---|---|---|---|---|---|---|
| [T01](tasks/M0.md#t01) | M0 | TODO | — | — | — | autorizzazione non ricevuta | — | — |
| [T02](tasks/M0.md#t02) | M0 | TODO | — | T01 | — | autorizzazione non ricevuta | — | — |
| [T03](tasks/M0.md#t03) | M0 | TODO | — | T01 | — | autorizzazione non ricevuta | — | — |
| [T04](tasks/M0.md#t04) | M0 | TODO | — | T01 | — | autorizzazione non ricevuta | — | — |
| [T05](tasks/M1.md#t05) | M1 | TODO | — | T04 | — | autorizzazione non ricevuta | — | — |
| [T06](tasks/M1.md#t06) | M1 | TODO | — | T04 | — | autorizzazione non ricevuta | — | — |
| [T07](tasks/M1.md#t07) | M1 | TODO | — | T05 | — | autorizzazione non ricevuta | — | — |
| [T08](tasks/M1.md#t08) | M1 | TODO | — | T05,T07 | — | autorizzazione non ricevuta | — | — |
| [T09](tasks/M1.md#t09) | M1 | TODO | — | T05,T07,T08 | — | autorizzazione non ricevuta | — | — |
| [T10](tasks/M1.md#t10) | M1 | TODO | — | T05,T07,T08 | — | autorizzazione non ricevuta | — | — |
| [T11](tasks/M1.md#t11) | M1 | TODO | — | T05,T06,T07,T08,T09,T10 | — | autorizzazione non ricevuta | — | — |
| [T12](tasks/M2.md#t12) | M2 | TODO | — | T11 | — | autorizzazione non ricevuta | — | — |
| [T13](tasks/M2.md#t13) | M2 | TODO | — | T11 | — | autorizzazione non ricevuta | — | — |
| [T14](tasks/M2.md#t14) | M2 | TODO | — | T12,T13 | — | autorizzazione non ricevuta | — | — |
| [T15](tasks/M2.md#t15) | M2 | TODO | — | T13 | — | autorizzazione non ricevuta | — | — |
| [T16](tasks/M2.md#t16) | M2 | TODO | — | T13,T15 | — | autorizzazione non ricevuta | — | — |
| [T17](tasks/M2.md#t17) | M2 | TODO | — | T06,T13,T15,T16 | — | autorizzazione non ricevuta | — | — |
| [T18](tasks/M2.md#t18) | M2 | TODO | — | T14,T15,T16,T17 | — | autorizzazione non ricevuta | — | — |
| [T19](tasks/M3.md#t19) | M3 | TODO | — | T18 | — | autorizzazione non ricevuta | — | — |
| [T20](tasks/M3.md#t20) | M3 | TODO | — | T18 | — | autorizzazione non ricevuta | — | — |
| [T21](tasks/M3.md#t21) | M3 | TODO | — | T19,T20 | — | autorizzazione non ricevuta | — | — |
| [T22](tasks/M3.md#t22) | M3 | TODO | — | T12,T21 | — | autorizzazione non ricevuta | — | — |
| [T23](tasks/M3.md#t23) | M3 | TODO | — | T20,T12 | — | autorizzazione non ricevuta | — | — |
| [T24](tasks/M3.md#t24) | M3 | TODO | — | T19,T20,T21 | — | autorizzazione non ricevuta | — | — |
| [T25](tasks/M3.md#t25) | M3 | TODO | — | T16,T21,T22,T23,T24 | — | autorizzazione non ricevuta | — | — |
| [T26](tasks/M3.md#t26) | M3 | TODO | — | T17,T24,T25 | — | autorizzazione non ricevuta | — | — |
| [T27](tasks/M4.md#t27) | M4 | TODO | — | T26 | — | autorizzazione non ricevuta | — | — |
| [T28](tasks/M4.md#t28) | M4 | TODO | — | T16,T24,T27 | — | autorizzazione non ricevuta | — | — |
| [T29](tasks/M4.md#t29) | M4 | TODO | — | T28 | — | autorizzazione non ricevuta | — | — |
| [T30](tasks/M5.md#t30) | M5 | TODO | — | T26 | — | autorizzazione non ricevuta | — | — |
| [T31](tasks/M5.md#t31) | M5 | TODO | — | T12,T30 | — | autorizzazione non ricevuta | — | — |
| [T32](tasks/M5.md#t32) | M5 | TODO | — | T30,T31 | — | autorizzazione non ricevuta | — | — |
| [T33](tasks/M6.md#t33) | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta | — | — |
| [T34](tasks/M6.md#t34) | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta | — | — |
| [T35](tasks/M6.md#t35) | M6 | TODO | — | T29,T32 | — | autorizzazione non ricevuta | — | — |
| [T36](tasks/M6.md#t36) | M6 | TODO | — | T33,T34,T35 | — | autorizzazione non ricevuta | — | — |

## Gate
| Gate | Stato | Evidenze/decisione |
|---|---|---|
| G0a | PENDING | — |
| G0b | PENDING | — |
| G1 | PENDING | — |
| G2 | PENDING | — |
| G3 | PENDING | — |
| G4 | PENDING | — |
| G5 | PENDING | — |
| G6 | PENDING | — |

## Active sessions and locks
| Session ID | Task | Owner | Branch/worktree | Claimed UTC | Owned paths/contracts | Handoff target | Requested model/effort | Actual model/effort |
|---|---|---|---|---|---|---|---|---|
| — | — | — | — | — | — | — | — | — |

## Blockers/decisions
- BASELINE-34: decisioni funzionali consolidate, [registro](../reviews/BASELINE-3.4.md); prompt operativo M0 pendente. Nessun codice autorizzato.
- M0: hardware autorizzazione/versioni, device, fixture, identity mechanism, session transport Identity, TTL tecnici, provider/fixture/limiti da verificare.

## Assignment metadata
[Routing T01–T36](AGENT-ROUTING.md) gives recommendations, not live assignments. Before spawn record requested model/effort, role, reason, lock and session; update actual ID/effort once exposed, Unknown if not exposed. Subtask IDs Txx.n in packet/handoff and active sessions, parent DONE only after all required acceptance. Escalations and token/credit metrics (if exposed) in linked handoffs; no invented metrics. Initial board unchanged: no assignments or implementation yet.
