# Handoff EV06b / WP-F amount matrix / subagent

- Timestamp UTC: 2026-12-03
- Parent session ID / task packet path: coordinator EV epic; docs/handoffs/20261203-EV-packet.md
- Handoff file destination: docs/handoffs/20261203-EV06b-amount-matrix.md (worktree bBasket-evF)
- Active lock paths: tests/bBasket.Api.Tests/Extraction/AmountMatrix/*
- Autore/role: subagent
- Requested / actual model ID and effort: Sonnet 5.5 / Unknown
- Escalation / delegation count: none / 0 (one session restart mid-task, resumed from the worktree)
- Usage metrics: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD: feature/ev06b-amount-matrix, e1eb456, uncommitted (new untracked folder only)
- Assigned task, R IDs, gate, owner: EV06b, R7 (matrix), WP-F
- Stato proposto: DONE candidate
- Spec/ADR consultate: ADR-36, RECEIPT-EVIDENCE-PLAN §1, §5-§7, §12 (WP-F), §13

## Scope e risultato
Permanent, deterministic, in-process regression framework for amount association. 16 scenarios x 2 oracle modes + 3 custom cases
(ROT rotated prices, DNOTE discount cited as Note, NULLAMT amount null with split cells) x 2 modes = 38 experiments. New synthetic
receipt (fictional merchant "BOTTEGA LUNARIA", 11 table rows incl. a discount, total 28,05), rendered with SkiaSharp at run time; no
binary fixtures, no data from the harness or any real receipt. Real code at every step: ReceiptExtractionTiles.Plan/Crop,
ReceiptTranscription.ReadAsync (fake provider per tile through AiHarness contract validation, refiner, merge),
ReceiptReferenceAssembler.Prepare/Prompt/Assemble, interpreter answered by a deterministic oracle that reads only the prompt,
ReceiptExtractionWireMapper.ToCheckpoint, domain ReceiptLedger.Evaluate (the DB-bound mapper is approximated as in the harness).
Per truth amount: outcome Assembled / ForeignUnverified / Flagged / Lost / Mis / Duplicated, association status, anomaly.
"Foreign" = the amount's source fragment box is nearer to another printed row (ground truth from the render).

Target (Expectations.cs): per scenario x mode, allowed outcomes for item rows and footer; never Lost/Mis/Duplicated. Gaps of the
current code are pending (skipped theory, reason names the WP; data rows carry it):
- WP-A: H1, H1T (both modes: 11 flagged, price only in cells), DNOTE (discount silently attached as annotation; also needs WP-B).
- WP-B: ROT/both (11 rows Mis, ledger Reconciled, 0 anomalies: D4), H4/desc and H4C/desc (total not recovered), NULLAMT (no recovery).
- WP-C: H5D/both (row duplicated), H5D0 both/desc (row lost silently).
- Separate skipped theory `Pending_association_status_is_assessed` (all 38): every assembled line must carry Verified (Unverified
  without boxes) once WP-B emits AmountAssociation; today NotAssessed.
Active today (24 target cases, green): H0, NAT, H2B, H3B, H5C, H5R, H2N/H3N/H4CN (flagged allowed where unreachable without boxes), etc.
Matrix output: test output and `amount-matrix.txt` in the test bin dir; verdict column PASS / PENDING WP-x / PENDING-NOW-PASSES.

## Modifiche
New folder tests/bBasket.Api.Tests/Extraction/AmountMatrix/: SyntheticReceipt.cs, TranscriberAnswers.cs, OracleInterpreter.cs,
AmountMatrixPipeline.cs, Expectations.cs, AmountMatrixTests.cs. No production, csproj, golden or shared file touched.
EV06c: remove the `pending:` argument of the entry in Expectations.cs when its WP lands (case moves to the active theory), remove
the Skip of `Pending_association_status_is_assessed`; check PENDING-NOW-PASSES in the matrix first.

## Test ed evidenze
| Comando | Ambiente | Exit | Esito | Evidenza |
|---|---|---|---|---|
| dotnet test tests\bBasket.Api.Tests --filter FullyQualifiedName~AmountMatrix (SDK 10.0.403, NoWarn NU1507) | fake provider, no DB | 0 | 29 passed, 2 skipped (theories, 14 + 38 rows pending) | matrix above |
| same + NativeLayoutGolden, ReceiptEvidence, ReceiptReferenceAssembler, ReceiptLayout, ReceiptTranscription, ReceiptSemantics, AiHarness | same | 0 | 155 passed, 2 skipped | golden untouched |
Not executed: DB-backed tests (Docker down, none written).

## Blocchi/rischi
- Rendering uses Consolas/Arial or the default typeface; refiner box snapping may differ slightly on Linux CI. Outcomes were designed
  not to depend on exact pixels, but H5D/H5S/H5R are the ones to watch on first CI run.
- Pending list was derived from the current behaviour; WP-B may choose Unverified where I expect Conflict (ROT allows both flagged
  forms) or recover differently for H4/H4C desc; adjust Expectations then.
- Expected-association set per scenario (Verified/Unverified; Unverified only without boxes) is my reading of plan §4-§5.
- Outcome classification uses wire fragments' boxes; a line without box on the amount fragment is treated as own-row.

## Ripresa
Next: coordinator commits the folder and handoff; EV06c flips after A, C, B. Do not copy the diagnostic harness' truth data.
Checklist: diff reviewed, tests recorded, no secrets/real data, handoff persisted, board/LATEST left to coordinator.
