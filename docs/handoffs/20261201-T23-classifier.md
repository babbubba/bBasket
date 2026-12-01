# Handoff t23-classifier / T23 / subagent (AI/backend)

- Timestamp UTC: 2026-12-01
- Parent session ID / task packet path: coordinator prompt, docs/execution/tasks/M3.md#t23
- Handoff file destination and transfer to coordinator (source + canonical path): docs/handoffs/20261201-T23-classifier.md in worktree bBasket-t23
- Active lock paths / claimed UTC: none held
- Autore/role (coordinator/subagent): subagent
- Requested / actual model ID and effort: sonnet/medium requested; actual Unknown
- Escalation / delegation count: none / 0
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: feature/t23-classifier @ C:\source\repos\babbubba\bBasket-t23, start 2318ddd, end = commit of this handoff
- Assigned task, R IDs, gate, owner: T23 MerchandiseClassifier, R-07/R-11, no gate, AI
- Stato proposto: REVIEW
- Handoff precedenti consultati: T20 catalog (taxonomy model), T12 harness
- Spec/ADR e versione consultate: docs/spec/05-ai-harness.md, M3.md#t23

## Scope e risultato
Callable, tested specialist service; NOT wired into the receipt job (T25). No migration, no DB writes, no live model.
- Contract: `merchandise-classify-v1` reviewed against spec 05 and kept unchanged (version and schema). Already strict (additionalProperties false, required fields nullable, GUID patterns, maxItems 20, name<=200, reason<=256). A v2 would invalidate stored AI configuration pins for no gain; semantic rules live in the service. Only the system prompt (Italian, `merchandise-it-1`) and MaxOutputTokens (2048 -> 4096) changed.
- Service `IMerchandiseClassifier.ClassifyAsync(ProcessingExecution, IReadOnlyList<MerchandiseItem>, ct)` -> one `MerchandiseOutcome` per item, in order (Decision Existing/Propose/Ambiguous/Unknown, MerchandiseProductId, Proposal{ProposedCanonicalName, CategoryId?}, Reason, Failure code?).
- Acceptance: whitelist PASS; already classified = zero provider calls PASS; unknown/empty taxonomy PASS; provider failure/timeout/budget/throw/cancel PASS; schema contract tests PASS; fake provider contract PASS; no live smoke (not requested).

## Modifiche
- New `Infrastructure/Classification/MerchandiseClassifier.cs` (namespace `bBasket.Infrastructure.Classification`; `Catalog` clashes with a property name in the model builders).
- Retrieval: Verified categories/products loaded read-only (cap 5000 each), token scoring in .NET (exact token 2, prefix 1 for abbreviations, full-term bonus), top K=10 per item (reduced automatically so the batch union stays <=180 IDs and the prompt <=28 KB); no match -> top-level then second-level categories. Matched products bring their category. No pg_trgm.
- Validation per item after schema: IDs must be in that item's own whitelist (product id only as `M`, category only as `C`), else Unknown/InvalidCandidate; Propose without name -> ProposalWithoutName; missing/duplicate decisions -> MissingDecision/DuplicateDecision; empty text, empty or duplicated correlation id -> Unknown. Chunks of 20 items, one call per chunk via `AiHarness.RunForJobAsync` (budget and config pin respected).
- `AiHarness.HasAllowedReferences`: for the merchandise contract only the subject (correlation) check remains in the harness; candidate IDs are checked per item by the classifier, so one invented ID rejects that item instead of the whole batch (ProductResolver unchanged). Consumers: none other.
- DI: `IMerchandiseClassifier`, `IMerchandiseModelRunner` registered in `AddInfrastructure`. Internal seams `IMerchandiseModelRunner` and `TaxonomyLoader` exist for tests.
- Logs: only counts and exception type names; model reason is bounded text returned to caller, never logged.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| run-tests.ps1 -Filter FullyQualifiedName~MerchandiseClassifierTests | .NET 10.0.403, PostgreSQL 18 container | 0 | 23 passed | MerchandiseClassifierTests.cs |
| run-tests.ps1 (full suite) | idem | 0 | 113 passed, 0 failed, 0 skipped | console |
Fake/scripted providers only; no live model.

## Blocchi/rischi
- Whole taxonomy is read per call (bounded 5000 rows); replace with indexed/pg_trgm query when T21 adds it and the taxonomy grows.
- Failure of a whole call (schema, malformed, budget) marks all items of that chunk Unknown with `Failure` set; T25 decides retry/review and must not treat Unknown+Failure as "no match".
- `Propose` output is only a suggestion; T24/T25 must turn it into a curator proposal. Category does not identify a commercial product.
- No conflicts with x1/t21 files (touched AiContracts/AiHarness/DependencyInjection lines only).

## Ripresa
T25: resolve `IMerchandiseClassifier` in the stage, pass items with `CurrentMerchandiseProductId` for known classified products, count one call budget unit per 20 items. Do not redo contract freeze. Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted; coordinator updates board/LATEST.
