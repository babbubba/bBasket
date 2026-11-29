# 08 — Quality, benchmark, gate e release

## Test pyramid
xUnit unit: decimal accounting, payment vs discount, unknown/null, alias scope/validity/collision, format snapshots, normalization dimensions, nutrition validation, state machines. Integration Testcontainers real PostgreSQL: migrations clean/upgrade, unique/FK/check, two workspace isolation across every private read/write/job/download/source, common catalog/prices cross workspace, approvals concurrent, idempotency/retry/lease fencing/crash/revision/void, storage failure/orphan cleanup. Contract tests: OpenAPI, generated client, JSON Schema per specialist, provider fake malformed/tool denial/timeout/cancel/budget; adversarial printed instructions treated as data. Playwright desktop/mobile viewport: upload → draft → correct → confirm → catalog enrich → reuse alias → prices; nutrition manual/photo; manual fallback; role separation, error states. Actual Android camera and upload, not just emulator. CI fake provider, no real receipts or private service calls. Log exact commands, exit code and artifact hash/version; failing/omitted test never green.

## Dataset and metrics
Private originals annotated by human; initial target 20 varied receipts across ≥3 chains + 10 nutrition labels, separate tuning and holdout (proposal, actual availability recorded). Include blurry/multipage/long, duplicates, weights, promos/returns/mixed payment, unknown store and ambiguity. Freeze ground truth and catalog snapshot; no learning across holdout. Synthetic fixtures in git; private originals/labels with restricted access. Compare A generalist vs B specialist baseline and C tool calling only if feasible; same input/validator/model settings or document differences. Count field exact-match, line precision/recall/F1, exact line amount/qty, total reconciliation pre-review, false product matches, verified alias hit rate, correction time, p50/p95 latency, calls/cost or resource use, invalid schema and failure. Report sample size and per-case errors, cold/warm split, no invented tokens/confidence. Provisional targets to approve M0: ≥95% line amount accuracy and ≥90% receipts reconciled pre-review on readable holdout; 100% exact verified alias tests and zero auto-match on ambiguous cases; zero cross-tenant leaks and duplicates; post-review exact arithmetic for all confirmed without exception; report manual correction time vs manual entry. If sample insufficient, label preliminary and do not claim readiness. B need not beat A on every metric; justify tradeoff. Disable optional repair/tools absent measurable benefit.

## Gates
| Gate | Exit evidence |
|---|---|
| G0 M0 | repository/env versions pinned; actual vision request and Android capture spike; data/hardware authorization; ADR open decisions and executable plan approved by committente |
| G1 M1 | reproducible build/compose/migrations, fake provider, CI and isolation primitives |
| G2 M2 | first receipt end-to-end including manual, failure/retry/reconcile/idempotent confirmation, actual vision tested |
| G3 M3 | global catalog/alias/merchandise flow A→B, curator/conflicts/version history and specialist routing tests |
| G4 M4 | price observations/source lifecycle, comparable bases and privacy tests |
| G5 M5 | nutrition manual/photo, optional/unknown/versioning, approval |
| G6 M6 | complete tests/eval, real Android, backup restore, security review, docs, all Must and no unresolved critical defects; committente acceptance |

Gates only passed with evidence and approvals where specified. If device/provider inaccessible, mark blocked and permit only separately authorized fake/manual development; no live claim. Release = private experimental build, not store or public cloud. Prepare reproducible instructions, config placeholders, startup/health, migration/backup/restore, rollback, incident notes, dependency/license review; record deviations and deferred risks. No production deployment unless explicitly authorized.

## Definition of Done
Task: acceptance criteria + relevant tests with evidence + review + docs/API/schema sync + handoff + no secrets + board updated by coordinator. Milestone: dependencies done, gate evidence, regression, open defects triaged, committente decision if scope/risk changed. Slice: all R-01…14 traceable, private deploy/restore and real Android/vision demonstrated or explicitly blocked (not complete).
