# Backlog esecutivo — Slice 01

Baseline draft. T01–T36 sono identificativi stabili; il prompt autorizza l'esecuzione, non questo documento. Prima di ogni milestone il gate precedente deve essere passato (eccezioni solo autorizzate e documentate). Dipendenze task aggiuntive nella tabella. Effort = ore di lavoro assistito Codex + verifica umana, non somma di tempo macchina o promessa di calendario. Ruoli suggeriti, non agenti runtime. Un agente può coprire più ruoli, senza saltare review.

## Stima e sequenza
| Milestone | Task | Gate | Ore (range) |
|---|---|---|---|
| M0 Fattibilità e decisioni | T01–T04 | G0 | 7–13 |
| M1 Fondamenta | T05–T11 | G1 | 11–22 |
| M2 Primo scontrino E2E | T12–T18 | G2 | 13–25 |
| M3 Catalogo e specialisti | T19–T26 | G3 | 13–25 |
| M4 Prezzi | T27–T29 | G4 | 4–8 |
| M5 Nutrizione | T30–T32 | G5 | 3–9 |
| M6 Consolidamento | T33–T36 | G6 | 7–15 |
| Totale | 36 | | 58–117 |

La stima precedente 43–66 ore era ottimistica e non decomposta su tutti i controlli; questo breakdown include esplicitamente spike hardware, sicurezza, restore, QA e governance. M0 deve ricalibrare sulla base di risultati reali, disponibilità fixture/device, riuso, parallelismo e tempi di review. Non comprimere criteri di accettazione per rispettare un budget. Critical path indicativo: M0 → schema/tenant → upload/vision/reconcile → conferma/review → catalog+matching → osservazioni e nutrizione → regressione. Prezzi e nutrizione possono proseguire in parallelo dopo G3 con file ownership distinta, ma G5 richiede G4 passato come gate di chiusura sequenziale; autorizzare il lavoro preparatorio in parallelo esplicitamente.

## Task atomici
### T01 — Audit repository e baseline
- Milestone: M0; owner suggerito: Architecture; dipendenze: —; requisiti: R-01,R-13,R-14; effort: 1–2 h.
- Fonti da caricare: [01](../spec/01-scope.md), [02](../spec/02-architecture.md), [08](../spec/08-quality-release.md).
- Lavoro: Inventaria branch/toolchain/accessi, verifica documenti e scope; registra gap e decisioni da approvare.
- Accettazione: Report stato reale e piano sessioni; nessun codice produttivo.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T02 — Spike Sparky vision
- Milestone: M0; owner suggerito: AI; dipendenze: T01; requisiti: R-11,R-12; effort: 2–4 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md), [08](../spec/08-quality-release.md).
- Lavoro: Verifica autorizzazione, discovery, modello e immagine consentita, schema e tool calling separati, timeout/latency; annota esiti e blocker.
- Accettazione: Richiesta vision reale con output verificato; se non disponibile G0 BLOCKED; tool calling non obbligatorio.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T03 — Spike Ionic Android
- Milestone: M0; owner suggerito: Frontend; dipendenze: T01; requisiti: R-02,R-12; effort: 2–4 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [07](../spec/07-api-ui.md), [08](../spec/08-quality-release.md).
- Lavoro: Seleziona matrice versioni, build debug minimale isolata, camera/upload HTTPS su device reale; test permesso negato e fallback file.
- Accettazione: Report dispositivo/versioni e foto consentita acquisita; nessuna pubblicazione.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T04 — Contratti e gate G0
- Milestone: M0; owner suggerito: Architecture; dipendenze: T01,T02,T03; requisiti: R-01,R-03,R-11,R-12,R-13,R-14; effort: 2–3 h.
- Fonti da caricare: [01](../spec/01-scope.md), [02](../spec/02-architecture.md), [03](../spec/03-domain.md), [05](../spec/05-ai-harness.md), [08](../spec/08-quality-release.md).
- Lavoro: Consolidare ERD/mapping, API v1, schema AI, accesso privato, policy contributi, budget/metriche/versioni, rivalutare effort; approvazione esplicita.
- Accettazione: ADR proposti risolti o blocker dichiarati, evidenze G0 e approvazione prima del codice.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T05 — Skeleton backend
- Milestone: M1; owner suggerito: Backend; dipendenze: T04; requisiti: R-12,R-14; effort: 1–2 h.
- Fonti da caricare: [02](../spec/02-architecture.md).
- Lavoro: Solution .NET, moduli e DI, OpenAPI/ProblemDetails, health, config validata, test projects.
- Accettazione: Build pulita, API health e test smoke; segreti assenti.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T06 — Skeleton frontend
- Milestone: M1; owner suggerito: Frontend; dipendenze: T04; requisiti: R-02,R-14; effort: 1–2 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [07](../spec/07-api-ui.md).
- Lavoro: Angular/Ionic standalone, route shell, locale IT, client generato, layout responsive, Capacitor config.
- Accettazione: Build/lint/typecheck, 360px e desktop, nessun segreto nel bundle.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T07 — Migration iniziale globale/privato
- Milestone: M1; owner suggerito: Database; dipendenze: T05; requisiti: R-03,R-05,R-07,R-09,R-10,R-14; effort: 2–4 h.
- Fonti da caricare: [03](../spec/03-domain.md).
- Lavoro: Implementa schema base approvato, constraints/indices e seed workspace test, tipi decimal e snapshot/versioning.
- Accettazione: DB vuoto migrabile, rollback/safety documentati, globali senza tenant owner e FK privati protette.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T08 — Contesto workspace e curator policy
- Milestone: M1; owner suggerito: Backend/Security; dipendenze: T05,T07; requisiti: R-03,R-12; effort: 2–4 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [03](../spec/03-domain.md), [07](../spec/07-api-ui.md).
- Lavoro: Actor/context server-side, filtri read/write, accesso blob/job, due workspace test; nessun header tenant arbitrario.
- Accettazione: Test isolamento read/write e stessa identità catalogo; actor normale non modifica globale.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T09 — Storage originale e staging
- Milestone: M1; owner suggerito: Backend; dipendenze: T05,T07,T08; requisiti: R-04,R-12,R-14; effort: 2–3 h.
- Fonti da caricare: [02](../spec/02-architecture.md).
- Lavoro: IObjectStorage filesystem, validation MIME/pixel/size, hash/keys, staging finalization, cleanup e download autorizzato.
- Accettazione: Test immutabilità, failure DB/blob, traversal, limiti, cross-tenant.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T10 — Queue job persistente
- Milestone: M1; owner suggerito: Backend; dipendenze: T05,T07,T08; requisiti: R-04,R-12; effort: 2–4 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [04](../spec/04-receipts.md).
- Lavoro: Claim/lease/fencing, retry/cancel, checkpoint, stale worker, idempotency, concurrency 1.
- Accettazione: Test claim concorrente, lease scaduta, restart e retry senza duplicati.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T11 — Compose e CI — G1
- Milestone: M1; owner suggerito: DevOps/QA; dipendenze: T05,T06,T07,T08,T09,T10; requisiti: R-12,R-13; effort: 1–3 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [08](../spec/08-quality-release.md).
- Lavoro: Dev DB+API+web+volumi; fake provider, test CI, lockfile, scanning; documentare comandi.
- Accettazione: Build e compose reproducibili, test CI e isolation primitives; G1 verificato.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T12 — Harness e provider adapter
- Milestone: M2; owner suggerito: AI; dipendenze: T11; requisiti: R-11,R-12; effort: 2–4 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md).
- Lavoro: Typed requests/results, config per specialist, prompt/schema registry, fake/replay, timeout/cancel/budget/telemetria.
- Accettazione: Contract test JSON invalido, unavailable, budget, cancellation, no secrets/log raw.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T13 — Receipt upload e manuale API
- Milestone: M2; owner suggerito: Backend; dipendenze: T11; requisiti: R-04,R-08; effort: 2–3 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [03](../spec/03-domain.md), [04](../spec/04-receipts.md), [07](../spec/07-api-ui.md).
- Lavoro: Draft, staging multi foto, idempotency, fingerprint warning, manual edit e job links.
- Accettazione: Upload multi pagina e manuale validi; retry non duplica; download autorizzato.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T14 — ReceiptExtractor vision
- Milestone: M2; owner suggerito: AI; dipendenze: T12,T13; requisiti: R-04,R-08,R-11; effort: 2–4 h.
- Fonti da caricare: [04](../spec/04-receipts.md), [05](../spec/05-ai-harness.md).
- Lavoro: Prompt/schema v1, evidence, strict parse, null non inventati, checkpoint e failure path.
- Accettazione: Fixture fake e live consentita; evidence/status; invalid schema non conferma.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T15 — Riconciliazione deterministica
- Milestone: M2; owner suggerito: Backend/QA; dipendenze: T13,T14; requisiti: R-08; effort: 2–4 h.
- Fonti da caricare: [04](../spec/04-receipts.md).
- Lavoro: Decimal, tipi riga, sconti inclusi, reso, pagamento misto, rounding, codici/warning.
- Accettazione: Golden unit test e anomalie; nessuna manipolazione importi per quadratura.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T16 — Conferma/revisione/void
- Milestone: M2; owner suggerito: Backend; dipendenze: T13,T15; requisiti: R-03,R-08,R-09,R-14; effort: 2–3 h.
- Fonti da caricare: [03](../spec/03-domain.md), [04](../spec/04-receipts.md), [06](../spec/06-prices-nutrition.md).
- Lavoro: Expected version, snapshot line ID stabile, idempotenza e audit; aggancio source lifecycle senza pubblicazione prematura.
- Accettazione: Test doppia conferma, stale, reprocess, eccezione fuori mercato, annullamento.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T17 — UX capture e review
- Milestone: M2; owner suggerito: Frontend; dipendenze: T06,T13,T15,T16; requisiti: R-02,R-04,R-08; effort: 2–4 h.
- Fonti da caricare: [07](../spec/07-api-ui.md).
- Lavoro: Camera/file adapter, progress/polling, preview/zoom, editor e warning, manuale, confirm, retry.
- Accettazione: Playwright percorso upload/fake e manuale, layout mobile/desktop e failure UX.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T18 — E2E primo scontrino — G2
- Milestone: M2; owner suggerito: QA/Coordinator; dipendenze: T14,T15,T16,T17; requisiti: R-02,R-04,R-08,R-11,R-12; effort: 1–3 h.
- Fonti da caricare: [04](../spec/04-receipts.md), [05](../spec/05-ai-harness.md), [08](../spec/08-quality-release.md).
- Lavoro: Annotare fixture reale in privato, test percorso live e fake/manuale, crash/retry/duplicate.
- Accettazione: Evidenze G2; non usare estrazione precedente come golden senza verifica.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T19 — Retailers e store resolution
- Milestone: M3; owner suggerito: Backend; dipendenze: T18; requisiti: R-03,R-05; effort: 1–2 h.
- Fonti da caricare: [03](../spec/03-domain.md), [07](../spec/07-api-ui.md).
- Lavoro: CRUD/proposte chain/legal/store, code/address/uncertainty, snapshot stampato.
- Accettazione: VAT non identifica store; unresolved non inventato; curatore e lookup testati.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T20 — Catalogo commerciale/tassonomia
- Milestone: M3; owner suggerito: Backend; dipendenze: T18; requisiti: R-03,R-05,R-07; effort: 2–3 h.
- Fonti da caricare: [03](../spec/03-domain.md), [07](../spec/07-api-ui.md).
- Lavoro: Brand, product, format, identifier, category, merchandise, invariants e search.
- Accettazione: GTIN check, cicli taxonomy, global read A/B, unità e formato ignoto supportati.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T21 — Alias resolver e candidate retrieval
- Milestone: M3; owner suggerito: Backend; dipendenze: T19,T20; requisiti: R-03,R-06,R-07; effort: 2–4 h.
- Fonti da caricare: [03](../spec/03-domain.md).
- Lavoro: Normalizzazione versionata, exact scope/validity/code/GTIN, conflict, private override, pg_trgm bounded.
- Accettazione: Verified alias skips AI; collision/changed format no auto-match; query parametrizzata.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T22 — ProductResolver
- Milestone: M3; owner suggerito: AI; dipendenze: T12,T21; requisiti: R-06,R-11; effort: 1–3 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md).
- Lavoro: Prompt/schema, batch unknown, shortlist bounded e validate candidate ids; Unknown/Ambiguous/New.
- Accettazione: Test ID inventato, ambiguous, known no call, provider failure leaves draft.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T23 — MerchandiseClassifier
- Milestone: M3; owner suggerito: AI; dipendenze: T20,T22; requisiti: R-07,R-11; effort: 1–2 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md).
- Lavoro: Candidate taxonomy retrieval, classify unclassified only, proposed names and reasons.
- Accettazione: Test existing/no call, wrong category/ID, unknown; no auto-create.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T24 — Curator proposals e revisioni globali
- Milestone: M3; owner suggerito: Backend/Security; dipendenze: T19,T20,T21; requisiti: R-03,R-05,R-06,R-07,R-14; effort: 2–4 h.
- Fonti da caricare: [03](../spec/03-domain.md).
- Lavoro: Approve/reject/conflict, identity uniqueness, stale, merge redirect; preview compatible retro corrections.
- Accettazione: Test concurrent proposals, private provenance hidden, 400→380 history unchanged.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T25 — Orchestrazione specialisti
- Milestone: M3; owner suggerito: Backend/AI; dipendenze: T16,T21,T22,T23,T24; requisiti: R-04,R-06,R-07,R-11; effort: 2–3 h.
- Fonti da caricare: [03](../spec/03-domain.md), [04](../spec/04-receipts.md), [05](../spec/05-ai-harness.md).
- Lavoro: Checkpoint routing conditionale, retry/budget, review draft, no direct writes; optional repair gated.
- Accettazione: Test call counts per known/unknown, partial failure, replay e stale input.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T26 — Catalog UI e flusso A→B — G3
- Milestone: M3; owner suggerito: Frontend/QA; dipendenze: T17,T24,T25; requisiti: R-03,R-05,R-06,R-07; effort: 2–4 h.
- Fonti da caricare: [07](../spec/07-api-ui.md), [08](../spec/08-quality-release.md).
- Lavoro: Catalog search/edit proposal, taxonomy, format/alias conflicts, review, approve, enrichment preview.
- Accettazione: A approves; B same global ID, no private reads; alias reuse and shrinkflation regression.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T27 — Motore prezzi normalizzati
- Milestone: M4; owner suggerito: Backend; dipendenze: T26; requisiti: R-09,R-07; effort: 1–2 h.
- Fonti da caricare: [03](../spec/03-domain.md), [06](../spec/06-prices-nutrition.md).
- Lavoro: Decimal mass/volume/count, drained vs net, variable weight, multipack, promotion distinction.
- Accettazione: Golden cases 400/420 g, quantity six, unknown and incompatible unit, no double multiplication.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T28 — PriceObservation/source projection
- Milestone: M4; owner suggerito: Backend/Security; dipendenze: T16,T24,T27; requisiti: R-03,R-09; effort: 2–3 h.
- Fonti da caricare: [03](../spec/03-domain.md), [06](../spec/06-prices-nutrition.md).
- Lavoro: Eligibility, private authorization, idempotent source lifecycle, correction/void/revoke; market DTO.
- Accettazione: Two workspace shared observations, no private source metadata, no duplicate, withdrawal tests.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T29 — Storico personale/mercato — G4
- Milestone: M4; owner suggerito: Frontend/QA; dipendenze: T28; requisiti: R-09; effort: 1–3 h.
- Fonti da caricare: [06](../spec/06-prices-nutrition.md), [07](../spec/07-api-ui.md), [08](../spec/08-quality-release.md).
- Lavoro: API filters/pagination, comparison UX with basis/currency/quality/date/store, tests.
- Accettazione: Comparable products across brands/stores; unknown excluded from normalized ranking; G4 evidence.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T30 — Nutrition domain/manuale
- Milestone: M5; owner suggerito: Backend; dipendenze: T26; requisiti: R-10,R-03; effort: 1–3 h.
- Fonti da caricare: [03](../spec/03-domain.md), [06](../spec/06-prices-nutrition.md).
- Lavoro: Capture/profile/value/version, unit/qualifier, base validation, private images, curator proposal.
- Accettazione: Manual entry, optional data, 100g/100ml/portion, approval and version tests.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T31 — NutritionExtractor
- Milestone: M5; owner suggerito: AI; dipendenze: T12,T30; requisiti: R-10,R-11; effort: 1–3 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md), [06](../spec/06-prices-nutrition.md).
- Lavoro: Vision prompt/schema, queue path, evidence and null/trace handling, review only.
- Accettazione: Fake/live permitted label, invalid output/manual fallback, retry safe.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T32 — Nutrition UI — G5
- Milestone: M5; owner suggerito: Frontend/QA; dipendenze: T30,T31; requisiti: R-10,R-02; effort: 1–3 h.
- Fonti da caricare: [06](../spec/06-prices-nutrition.md), [07](../spec/07-api-ui.md), [08](../spec/08-quality-release.md).
- Lavoro: Manual/camera label, review, profile revision/history, approve flow.
- Accettazione: E2E manual/photo, optional, cross tenant private images, G5 evidence.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T33 — Eval A/B e optional C
- Milestone: M6; owner suggerito: AI/QA; dipendenze: T29,T32; requisiti: R-11,R-08; effort: 2–5 h.
- Fonti da caricare: [05](../spec/05-ai-harness.md), [08](../spec/08-quality-release.md).
- Lavoro: Freeze annotated private dataset, compare same validator/catalog, metrics and errors, optional tools/repair measured only.
- Accettazione: Versioned report with sample counts, thresholds approved, limitations and recommendations.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T34 — Security e restore
- Milestone: M6; owner suggerito: Security/DevOps; dipendenze: T29,T32; requisiti: R-03,R-12,R-14; effort: 2–4 h.
- Fonti da caricare: [02](../spec/02-architecture.md), [08](../spec/08-quality-release.md).
- Lavoro: Review authorization all paths, logs/secrets/retention, migration upgrade, backup consistent DB/blob and actual restore.
- Accettazione: Cross-tenant zero leak tests, restore verification and operational runbook.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T35 — Android e regressioni finali
- Milestone: M6; owner suggerito: Frontend/QA; dipendenze: T29,T32; requisiti: R-02,R-12; effort: 2–4 h.
- Fonti da caricare: [07](../spec/07-api-ui.md), [08](../spec/08-quality-release.md).
- Lavoro: Build debug on device, camera rotation/permissions/slow network/long receipt, desktop E2E, accessibility.
- Accettazione: Actual device evidence, CI regression, issue list; no store publication.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.

### T36 — Acceptance G6 e handoff Slice 01
- Milestone: M6; owner suggerito: Coordinator/QA; dipendenze: T33,T34,T35; requisiti: R-01,R-12,R-13,R-14; effort: 1–2 h.
- Fonti da caricare: [01](../spec/01-scope.md), [08](../spec/08-quality-release.md).
- Lavoro: Traceability all R, verify gate evidence, docs runbook, backlog deferred, review commit and acceptance.
- Accettazione: No unresolved critical defect; committente accepts or board BLOCKED, no claim of release otherwise.
- Evidenza obbligatoria: test/comandi effettivi, report o artifact sanitizzato indicizzato, diff/commit, review e handoff. Non scrivere DONE nel backlog.


