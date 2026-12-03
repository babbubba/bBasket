# Handoff EV02 / WP-B spatial association, notes, Total, prompt v6 / subagent

- Timestamp UTC: 2026-12-03T22:46Z
- Parent session ID / task packet path: coordinator EV session; packet = EV02 task message + `EV-common-brief.md` (coordinator scratchpad, not in repo)
- Handoff file destination and transfer to coordinator (source + canonical path): `bBasket-evB/docs/handoffs/20261203-EV02-spatial-association.md` (worktree, uncommitted) → same canonical path on integration
- Active lock paths / claimed UTC: `ReceiptReferenceAssembler.cs` (except Prepare, WP-A), `ReceiptSpatialRules.cs` (new), `AiContracts.cs` (v6 only), `Schemas/receipt-interpret-v6.json` (new), `ReceiptSpatialAssociationTests.cs` (new), `AmountMatrix/Expectations.cs` + `AmountMatrixTests.cs` (pending flags only, per coordinator). Released on handoff.
- Autore/role (coordinator/subagent): subagent (WP-B)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: actual `claude-opus-5-5`, effort Unknown; development + spatial design
- Escalation (prior attempts, cause, next model) / delegation count: one session restart + one context compaction, resumed from worktree state; no delegation
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/ev02-spatial-association` in `C:\source\repos\babbubba\bBasket-evB`; start e1eb456, merged 8e818ec (fast-forward, stash → merge → pop, no conflicts); end HEAD 8e818ec + uncommitted diff (below). No commit, no push.
- Assigned task, R IDs, gate, owner: EV02 = WP-B of epic EV (ADR-36, RECEIPT-EVIDENCE-PLAN §5), defects D3/D4/D5 + prompt v6; owner WP-B subagent
- Stato proposto: REVIEW (DONE candidate except the native golden, which needs a coordinator decision: additive diff, see below)
- Handoff precedenti consultati: none beyond the coordinator messages (WP-A/WP-C/WP-F integrated at 8e818ec)
- Spec/ADR e versione consultate: ADR-36, docs/execution/RECEIPT-EVIDENCE-PLAN.md §3, §5, §8

## Scope e risultato
Non-scope: Prepare/ReceiptEvidence (WP-A), tile merge (WP-C), stage/context-limit mapping (WP-E), UI labels (WP-G), DB/mapper/eligibility (`amount_association` column, §8).

Completed (verified by tests):
- **D4, rule `spatial-v1`** (`ReceiptSpatialRules`): every accepted economic association (line amount, discount/rounding, applied payment/tender/change, printed Total, and optional quantity/unit price/VAT) is checked after all events are known. Three-valued geometry with tolerance by box quality (fraction of box height): Refined 0.10, Detected 0.25, Estimated 0.50, unknown → 0.50. Outcomes: `SameRow`/`Stacked` → Verified, `Foreign` (`AmountOnForeignRow`), `Beyond` (`AmountBeyondForeignRow`) → Conflict, crossed vertical order (`CrossedAmountOrder`) demotes only claims not verified on their own row; otherwise Unverified. No box → Unverified (also for a price in the same printed line as its description: plan §5 "Senza box: Unverified"). Conflict → amount (and q/unit price) null, adjustment/payment/Total removed, anomaly `AmountAssociationConflict`, even when the total reconciles. `AiReceiptWireLine.AmountAssociation` set on every assembled line (Verified/Unverified/Conflict; null amount → Unverified); warning `AmountAssociationUnverified`. Stacked multi-line articles do not produce false conflicts.
- **Optional fields (coordinator addendum, H5D)**: a quantity/unit price/VAT token printed on, or beyond, a row cited by another fact/event is dropped (`DroppedField`, reason `SpatialConflict`); if another fact/event cites that fragment, the fragment leaves the event (not in FragmentIds/RawText) and the token is released; the line is never Verified (Verified → Unverified).
- **D3 recovery**: a missing amount (cited rows print no money) is recovered only from the single unused money token of uncited fragments on a *verified* visual row with no ambiguous candidate, warning `AmountFromVisualRow`. Not when the interpreter named a printed token of another value (ROT/desc: a row read with another row's price stays flagged, never "corrected"). Total: widened like events; label-only Total deferred until all events are known, then same recovery or, without boxes, the next printed fragment holding only one amount (+ currency), warning `TotalFromAdjacentRow`; otherwise the existing `DroppedField`/`MissingFact:Total`. Payments/tender recover the same way.
- **D5**: a Note on an economic row → anomaly (`AmountOnAnnotationRow`, `EconomicRowAsNote` when an uncited amount is on, or may be on, its visual row, or a TableRow with digits beyond cell 0); plain annotations still attach.
- **Evidence conflicts** (WP-C/WP-A): `TileEconomicDisagreement`/`TileRowDuplicated` → `TileMergeConflict` anomaly; `TextCellsDisagree`/`AmountOnlyInText` → `UncoveredAmount`; `TileReadDisagreement` → warning only.
- **Prompt v6**: `AiContracts.ReceiptV6` (`receipt-interpret-v6`, response schema = byte copy of v5), NOT default (`VersionFor` still v5). `ReceiptReferenceAssembler.Prompt(evidence, contractVersion)` emits compact `row` (visual row id `R{n}`, null when ambiguous) and token `cell`; v5 prompt and instructions byte-identical (shared const). Security does not depend on the prompt.
- Assemble uses `fragment.ToWireFragment(geometry.PageIndex, geometry.Id)` (coordinator instruction).

Acceptance:
| Criterion | Result | Evidence |
|---|---|---|
| correct rows Verified | PASS | `Amounts_printed_on_the_row_of_their_article_are_verified` |
| rotated prices → Conflict though total reconciles | PASS | `Prices_rotated_by_one_row_are_conflicts...`, matrix ROT/both |
| Estimated within tolerance not Conflict | PASS | spatial tests (Estimated → Unverified) |
| no boxes → Unverified | PASS | `Without_boxes_every_association_is_unverified...`, matrix H2N/H3N/H4CN |
| discount as Note → anomaly | PASS | spatial tests, matrix DNOTE |
| footer Total recovered or anomaly | PASS | spatial tests, matrix H4/desc, H4C/desc, H4CN |
| multi-line items | PASS | two-row/stacked tests, golden multi_line_item (Unverified, no conflict) |
| quantity × unit price rows | PASS | `Quantity_and_unit_price_on_the_row_above...` |
| H5D optional VAT from foreign row | PASS | `A_vat_rate_taken_from_another_articles_row...`, matrix H5D/both |
| amount matrix all PASS, association theory enabled | PASS | 106/106 minus 1 skipped empty pending theory |
| native golden green without regeneration | **FAIL (expected, additive)** | see diff below; golden NOT regenerated |

## Modifiche
`git diff --stat` (tracked): AiContracts.cs 20; ReceiptReferenceAssembler.cs 344; AmountMatrixTests.cs 4; Expectations.cs 28 (4 files, 369+/27-). New: `src/backend/bBasket.Infrastructure/Extraction/ReceiptSpatialRules.cs` (189 lines), `src/backend/bBasket.Infrastructure/Ai/Schemas/receipt-interpret-v6.json`, `tests/bBasket.Api.Tests/ReceiptSpatialAssociationTests.cs` (26 tests), this handoff.
- `Expectations.cs`: `pending:` removed for H1, H1T (both), H4/desc, H4C/desc, H5D/both, H5D0 (both), ROT/both, DNOTE (both), NULLAMT (both) — 14 entries, all now PASS. No expectation changed.
- `AmountMatrixTests.cs`: Skip removed from `Pending_association_status_is_assessed` (all 38 cases pass). `Pending_target_amount_behaviour` keeps its Skip and now has no data (EV06c may delete it).
- Reason constants for WP-G UI labels: `AmountOnForeignRow`, `AmountBeyondForeignRow`, `CrossedAmountOrder` (ReceiptSpatialRules), plus existing `EconomicRowAsNote`, `SpatialConflict`; warnings `AmountFromVisualRow`, `TotalFromAdjacentRow`, `AmountAssociationUnverified`.
- Interface note for WP-E: when v6 becomes default the stage must call `ReceiptReferenceAssembler.Prompt(evidence, version)` and map a prompt over `MaxPromptBytes` (32 KiB) to ContextLimit. Measured on 400 synthetic fragments/400 tokens: v5 35 585 B, v6 40 569 B (≈12.5 B/fragment overhead) — both exceed 32 KiB at that size; the absolute assertion was removed, the overhead bound (≤15 B/fragment) stays.

**Native golden diff (NOT committed, golden restored, `git status` clean on Golden/)**: 6 `*.assemble.json` change, additive only (213+/49-, all 49 removals are the same line re-emitted with a trailing comma): `"AmountAssociation": "Verified"` on every line (23), `"Unverified"` on multi_line_item FORMAGGIO/SALUME (stacked Estimated rows) + warning `AmountAssociationUnverified` there; from `ToWireFragment` (WP-A): `"Role": "TableRow"/"TableHeader"` and `"Cells": [...]` on table rows. evidence.json and prompt.txt unchanged. Full diff saved in coordinator scratchpad `golden2.diff`. Coordinator decides whether to regenerate (`BBASKET_REGEN_GOLDEN=1`).

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter AmountMatrix\|ReceiptSpatialAssociation\|NativeLayoutGolden\|ReceiptEvidence\|ReceiptReferenceAssembler\|ReceiptLayout\|ReceiptTranscription\|ReceiptSemantics\|AiHarness` | SDK 10.0.403, fake/offline | 1 | 246 pass, 6 fail (golden only), 1 skip | golden additive diff above |
| `dotnet test tests/bBasket.Api.Tests --no-build` (full project) | same | 1 | 633 pass, 6 fail (same golden), 144 skipped | DB/Docker tests skipped |
| `BBASKET_REGEN_GOLDEN=1 ... --filter NativeLayoutGolden` then restore from backup | same | 0 | diff measured only | golden files restored, unchanged in git |
| amount matrix | offline | 0 (subset) | all 38 experiments PASS, 0 lost/mis/dup | `amount-matrix.txt` in test bin |
DB tests: not executed: Docker down. No live/cloud/Sparky calls; all fixtures synthetic (fictional merchants/items).

## Blocchi/rischi
- Golden needs coordinator decision (additive diff; part of it comes from WP-A `ToWireFragment`).
- Without boxes every line is Unverified → with eligibility-v2 (§8) all such prices go to PendingReview: intended by plan §5, but a product-visible change once §8 lands.
- ROT/desc and H2N/H3N/H5S desc-only answers end Flagged (amount null) rather than recovered: correct per "never from an uncertain position", but more review work on real receipts read that way.
- A transcription that pairs every price box with the wrong row (ROT) is not detectable geometrically when the interpreter follows the transcription; it is caught only when the interpreter names the printed price elsewhere.
- Optional-field check uses rows cited by other facts/events; an uncited foreign row is caught only via Beyond/Foreign of cited rows.

## Ripresa
Next: coordinator reviews diff, decides on golden regeneration, commits on `feature/ev02-spatial-association` and integrates. Do NOT redo: merge of 8e818ec, matrix pending removals. Checklist: diff reviewed ✔, tests recorded ✔, secrets excluded ✔ (no real receipt data), handoff persisted ✔, coordinator notified (via final report) ✔. Board/LATEST untouched.
