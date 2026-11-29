# Backlog esecutivo — Slice 01 (3.4 — consolidata)

Indice compatto; leggere solo il file della milestone e le sezioni del task. T01–T36 restano stabili. Effort = ore di lavoro assistito Codex + verifica umana, non elapsed time garantito. Decisioni funzionali approvate; esecuzione solo con prompt operativo separato. Autonomia per milestone, stop solo blocker reale/materiale o permesso mancante. G0a precede codice produttivo; T02 è lo spike live M0, T03 è differito a M6. M1 richiede G0a+G0b PASS, salvo eccezione esplicita G0a PASS per fake/manuale M1/M2, stop prima di T18/G2 PASS. G0b PASS non sostituibile da mock. G1→G2→G3; dopo G3, G4 e G5 indipendenti/paralleli con ownership distinta; G6 richiede entrambi. Dipendenze task nei file, gate policy in [quality](../spec/08-quality-release.md). Nessun task DONE nel backlog.

| Milestone | Task | Gate | Ore (range) |
|---|---|---|---|
| [M0 — Fattibilità e decisioni](tasks/M0.md) | T01,T02,T04 | G0a/G0b | 8–15 |
| [M1 — Fondamenta](tasks/M1.md) | T05–T11 | G1 | 13–24 |
| [M2 — Scontrino personale E2E](tasks/M2.md) | T12–T18 | G2 | 16–29 |
| [M3 — Catalogo e specialisti](tasks/M3.md) | T19–T26 | G3 | 15–28 |
| [M4 — Prezzi e spesa](tasks/M4.md) | T27–T29 | G4 | 5–10 |
| [M5 — Nutrizione](tasks/M5.md) | T30–T32 | G5 | 3–9 |
| [M6 — Consolidamento](tasks/M6.md) | T03,T33–T36 | G6 | 6–13 |
| Totale | 36 | | 66–128 |

Effort aggiornato indicativo 66–128 h, non benchmark. Admin AI e tema aggiungono lavoro; eval comparativo non obbligatorio. Quartz riduce infrastruttura custom e vision-first evita doppia pipeline; nessun risparmio misurato, stima 66–128 h invariata provvisoriamente. M0 ricalibra dopo spike, includendo bootstrap agentico di T01 (effort non misurato); priorità primo verticale M2, test minimi risk-based. G4/G5 paralleli dopo G3, ownership separata. Non comprimere gli invarianti di integrità/sicurezza.

## Indice task (ricerca rapida)
- [T01 — Audit repository e baseline](tasks/M0.md#t01)
- [T02 — Spike Sparky vision](tasks/M0.md#t02)
- [T03 — Spike Ionic Android](tasks/M6.md#t03)
- [T04 — Contratti e gate G0](tasks/M0.md#t04)
- [T05 — Skeleton backend](tasks/M1.md#t05)
- [T06 — Skeleton frontend](tasks/M1.md#t06)
- [T07 — Migration iniziale globale/privato](tasks/M1.md#t07)
- [T08 — Contesto workspace e curator policy](tasks/M1.md#t08)
- [T09 — Storage originale e staging](tasks/M1.md#t09)
- [T10 — Quartz.NET persistent scheduling](tasks/M1.md#t10)
- [T11 — Compose e CI — G1](tasks/M1.md#t11)
- [T12 — Harness e provider adapter](tasks/M2.md#t12)
- [T13 — Receipt upload e manuale API](tasks/M2.md#t13)
- [T14 — ReceiptExtractor vision](tasks/M2.md#t14)
- [T15 — Riconciliazione deterministica](tasks/M2.md#t15)
- [T16 — Conferma/revisione/void](tasks/M2.md#t16)
- [T17 — UX capture e review](tasks/M2.md#t17)
- [T18 — E2E primo scontrino — G2](tasks/M2.md#t18)
- [T19 — Retailers e store resolution](tasks/M3.md#t19)
- [T20 — Catalogo commerciale/tassonomia](tasks/M3.md#t20)
- [T21 — Alias resolver e candidate retrieval](tasks/M3.md#t21)
- [T22 — ProductResolver](tasks/M3.md#t22)
- [T23 — MerchandiseClassifier](tasks/M3.md#t23)
- [T24 — Curator proposals e revisioni globali](tasks/M3.md#t24)
- [T25 — Orchestrazione specialisti](tasks/M3.md#t25)
- [T26 — Catalog UI e flusso A→B — G3](tasks/M3.md#t26)
- [T27 — Motore prezzi normalizzati](tasks/M4.md#t27)
- [T28 — PriceObservation/source projection](tasks/M4.md#t28)
- [T29 — Storico personale/mercato — G4](tasks/M4.md#t29)
- [T30 — Nutrition domain/manuale](tasks/M5.md#t30)
- [T31 — NutritionExtractor](tasks/M5.md#t31)
- [T32 — Nutrition UI — G5](tasks/M5.md#t32)
- [T33 — Smoke ed eval mirati specialisti](tasks/M6.md#t33)
- [T34 — Security e restore](tasks/M6.md#t34)
- [T35 — Android e regressioni finali](tasks/M6.md#t35)
- [T36 — Acceptance G6 e handoff Slice 01](tasks/M6.md#t36)

Routing iniziale per tutti i task: [AGENT-ROUTING](AGENT-ROUTING.md). Il coordinatore delega task READY, non milestone intere; sottotask operativi Txx.n non cambiano la matrice canonica. [Token e toolchain Windows](TOKEN-OPTIMIZATION.md).
