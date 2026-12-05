# Handoff EV06c / WP-F final amount matrix / test subagent

- Timestamp UTC: 2026-12-04
- Parent session ID / task packet path: coordinator message "EV06c"; plan `docs/execution/RECEIPT-EVIDENCE-PLAN.md` (WP-F)
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261204-EV06c-final-matrix.md` on `feature/ev06c-final-matrix` (worktree `bBasket-evF`)
- Active lock paths / claimed UTC: released. Owned: `tests/bBasket.Api.Tests/Extraction/AmountMatrix/{AmountMatrixTests.cs,Expectations.cs}`
- Autore/role (coordinator/subagent): subagent (tests)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: Unknown / Claude Opus 5.5, effort not exposed
- Escalation (prior attempts, cause, next model) / delegation count: none / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `feature/ev06c-final-matrix` in `C:\source\repos\babbubba\bBasket-evF`, from origin/dev `96adc4a`; end HEAD = the commit of this handoff
- Assigned task, R IDs, gate, owner: EV06c (R7 of the EV plan), owner this subagent
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): DONE candidate
- Handoff precedenti consultati: `20261203-EV06b-amount-matrix.md`, `20261203-EV03-tile-merge.md` (addendum), `20261203-EV02-spatial-association.md`, `20261204-EV-INT.md`
- Spec/ADR e versione consultate: ADR-36, RECEIPT-EVIDENCE-PLAN §WP-F

## Scope e risultato
Close the matrix now that WP-A, C, B and D are on dev. Tests only, no production code.

- **Pending markers:** there were none left in `Expectations.cs`. EV02 (`98a3d28`) had removed all 14 (H1, H1T, H4/desc, H4C/desc, H5D/both, H5D0, ROT/both, DNOTE, NULLAMT), and the EV03 addendum's H5D/both had already been closed by EV02. The only trace of the mechanism was an empty skipped theory, which still showed up as "1 skipped". **Remaining pending cases: none.**
- **Pending mechanism removed:**
  - the `Pending` field and `IsPending`;
  - the skipped `Pending_target_amount_behaviour` theory;
  - the PENDING verdicts of the printed matrix;
  - the unused `AssociationPending` constant.

  `Pending_association_status_is_assessed` is renamed `Association_status_is_assessed`. Every experiment now runs as an active test.
- **New invariant `A_row_not_assembled_exactly_never_reconciles_the_ledger`** (50 cases): a flagged row, or a wrong value kept Unverified or Conflict, never leaves the ledger `Reconciled`. Together with the market gate (eligibility-v2) this keeps a wrong amount out of the reconciled ledger and out of shared prices.
- **Final matrix (Linux SDK container):** 50 experiments, all PASS, 0 silent problems (lost, mis-associated or duplicated). Ledger `Reconciled` only where every row is assembled on its own row.
- **H5D/both (EV03 addendum):** checked with a temporary probe, which was removed and not committed. The tile merge keeps a single TONNO line (`10%`, 4,65, Unverified, warning `TileReadDisagreement`) citing only its own fragment, so there is no foreign citation any more. The assembler implements the `SpatialConflict`/`DroppedField` path (`ReceiptReferenceAssembler.cs`, lines ~381, 387 and 769).
- **Probe across all 50 runs:** no line has a wrong VAT. The only wrong amount is NEIGH/both (YOGURT reads 3,18): Unverified, with an anomaly and the ledger in NeedsReview.

| Criterion | Result | Evidence |
|---|---|---|
| Pending markers that now pass are removed | PASS (none were left; mechanism removed) | `Expectations.cs` |
| Real open defects kept with a reason | n/a (none) | matrix: 50/50 PASS |
| No silent loss, mis-association or double counting | PASS | `Target_amount_behaviour_holds` 50/50 |
| A wrong amount never reconciles the ledger | PASS | new theory 50/50 |
| Matrix filters and full suite | PASS | see tests |

## Modifiche
- `tests/bBasket.Api.Tests/Extraction/AmountMatrix/Expectations.cs`: `Expectation` without `Pending`; doc updated; `AssociationPending` removed.
- `tests/bBasket.Api.Tests/Extraction/AmountMatrix/AmountMatrixTests.cs`:
  - data source `Every` only;
  - skipped theory removed;
  - new ledger invariant;
  - rename to `Association_status_is_assessed`;
  - verdict PASS/FAIL only.
- No production code, OpenAPI or migration change.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test --filter AmountMatrix` (before the changes) | SDK 10.0.404 Linux container, fake provider | 0 | PASS | 165 passed, 1 skipped (empty pending theory) |
| `--filter AmountMatrix\|NativeLayoutGolden` (after) | same | 0 | PASS | 224 passed, 0 skipped |
| `dotnet build src/backend/bBasket.sln --no-incremental` | same | see report | | |
| full `dotnet test tests/bBasket.Api.Tests` (PostgreSQL 18.7) | same | see report | | |

Live calls: none (fake provider). Matrix on Windows not run; on Linux the synthetic receipt uses the font-free block glyphs added in EV-INT.

## Blocchi/rischi
None of the matrix cases can bring a wrong amount into the reconciled ledger or the market:
- every wrong or missing amount is flagged or kept Unverified or Conflict;
- the ledger is NeedsReview whenever a row is not exact;
- the market accepts only Verified, edited or attested amounts.

Known consequences, by design (ADR-36, not defects):
- **No-box transcribers:** with H2N/H3N/H4CN, ledgers reconcile but every line is Unverified, so those receipts feed no shared prices until the owner attests.
- **Wrong amount kept for review:** an interpreter taking the neighbour row's amount (NEIGH/both) keeps the wrong value on the draft line as Unverified with an anomaly. It reaches the personal history only if the owner confirms without correcting it.
- **Accepted risk:** the two-row item described in ADR-36 «Calibrazione e limiti noti».

## Ripresa
Coordinator: review and merge `feature/ev06c-final-matrix` into dev, then update the TASKBOARD/LATEST EV06c row. Do not reintroduce pending markers: a regression must fail the active theory. Checklist: diff reviewed, tests recorded, no secrets (synthetic data only), handoff persisted.
