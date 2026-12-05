# Handoff EVR3 / EV residual risks A+B / subagent

- Timestamp UTC: 2026-12-05
- Parent session ID / task packet path: EV coordinator, message "EVR1 final round" (client decision on the two residual risks of ADR-36)
- Handoff file destination and transfer to coordinator (source + canonical path): `C:\source\repos\babbubba\bBasket-evR3\docs\handoffs\20261205-EVR3-residual-risks.md` (same canonical path on the branch)
- Active lock paths / claimed UTC: `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`, the tests listed under Modifiche; released at the end of this handoff
- Autore/role (coordinator/subagent): subagent (EVR1 continued in a new worktree)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: actual claude-opus-5-5, effort Unknown; routing chosen by the coordinator
- Escalation (prior attempts, cause, next model) / delegation count: none / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `fix/ev-residual-risks`, worktree `C:\source\repos\babbubba\bBasket-evR3`, start HEAD 7d8f2c3, uncommitted diff (no commit)
- Assigned task, R IDs, gate, owner: EV residual risks A (two complete article rows, ambiguous association) and B (last article absorbed as the total or a payment); no gate; owner coordinator
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW
- Handoff precedenti consultati: `20261204-EVR1-review-core.md` (rounds 1–5)
- Spec/ADR e versione consultate: ADR-36 (accepted risk mn1 and absorbed-item residual), probes ZzReviewProbes / ZzReviewProbes2 / ZzReviewProbes4 (scratchpad, never committed)

## Scope e risultato
Goal: close the two residual risks with the smallest change, no merchant, model or vocabulary heuristics. Non-scope: automatic recovery of the lost article, prompt, golden, other modules.

**Risk A, PASS.** New rule `DescribedAmountRow`, applied in the existing demotion block for lines. An amount verified only by stacking (`!OnOwnRow`: not on the row of the claim's first positioned row) becomes Unverified when the claim cites two described rows, one on the amount's visual row and one off it. A fragment is described when it opens with a letter before its first digit. Structure only (letters before digits), language-agnostic, no vocabulary.
- R1 (two complete article rows, amount on the second) and N2c (description above, quantity, unit price and amount on the next article's row) are no longer Verified.
- Detail rows open with their numbers and stay Verified: "2 x 0,60 1,20", "0,350 kg x 12,00 EUR/kg 4,20" with Refined boxes, a quantity row above the article, the FORMAGGIO/SALUME-style golden (unchanged).
- The amount is never removed and never a Conflict: only Verified becomes Unverified.

**Risk B, PASS.** In `AdoptLabels`, a label adopted from the visual row (not cited by the answer) now needs confirmation from cited payments:
- a total: cited payments, all printed after it, pay exactly that total;
- a payment, tender or change: a cited total exists and the cited payments pay exactly it.

Otherwise nothing is adopted and the existing path applies. The amount is kept, Unverified, and the label row gets an `UncitedRow/UncitedTextOnAmountRow` anomaly. That makes the coverage incomplete, so the ledger cannot be Reconciled.
- Q2b (last article's amount box cited as the total, real total missing), Q5 (article amount box cited as a payment, no total) and Q1 (subtotal box cited as the total, no payments) now go to review, and the anomaly names the article description.
- Q2 and Q2c (real total present but uncited) stay in review through `UncoveredPrintedAmount`. In Q2c the article description is not named; the brief accepts this.
- The round-5 real footer (total adopted, voucher + card after it, uncited summary row in between) still reconciles.

| Criterion | Result | Evidence |
|---|---|---|
| R1 not Verified | PASS | `ReceiptAmountIntegrityRound2Tests.A_claim_citing_two_complete_article_rows_with_the_amount_on_the_second_is_kept_but_not_verified` (formerly the accepted-risk test) |
| N2c not Verified | PASS | `ReceiptResidualRiskTests.An_amount_reached_through_the_next_articles_full_row_with_quantity_and_unit_price_is_not_verified` |
| Detail rows stay Verified | PASS | `ReceiptResidualRiskTests` (weighed Refined, counted Refined), Round2 widened detail, `ReceiptSpatialAssociationTests` quantity row above, NativeLayoutGolden unchanged |
| Q2b in review, never reconciled | PASS | `ReceiptResidualRiskTests.The_last_article_amount_box_cited_as_the_total_of_a_cropped_receipt_...` |
| Q5 in review | PASS | `ReceiptResidualRiskTests.An_article_amount_box_cited_as_a_payment_without_a_cited_total_is_reported` |
| Q1 in review | PASS | `ReceiptResidualRiskTests.A_subtotal_amount_box_cited_as_the_total_without_payments_is_reported` |
| Total adopted without confirming payments now in review | PASS | `ReceiptAmountIntegrityRound3Tests...with_no_payment_confirming_it_is_kept_unverified_and_its_row_reported` (ledger not Reconciled) |
| Real footer still reconciles | PASS | `ReceiptAmountIntegrityRound5Tests.A_total_followed_by_an_uncited_payment_summary_row_...` and the Round3 total-with-payment test (ledger Reconciled) |

## Modifiche
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`:
  - `DescribedAmountRow` + `OpensWithText` (risk A), called from the line demotion block;
  - in `AdoptLabels`: `statedTotal` and the payment confirmation (risk B). The round-5 window exemption now checks the lines only, because the payment condition is always required.
- `tests/bBasket.Api.Tests/Extraction/ReceiptResidualRiskTests.cs` (new): 6 tests.
- `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound2Tests.cs`: the accepted-risk test now expects Unverified (amount kept, no Conflict).
- `tests/bBasket.Api.Tests/Extraction/ReceiptAmountIntegrityRound3Tests.cs`: the total-adoption test is split in two:
  - with a confirming payment: adopted, Reconciled;
  - without payments: Unverified, label reported, not Reconciled.
- `tests/bBasket.Api.Tests/ReceiptSpatialAssociationTests.cs` (outside `Extraction/**`, a necessary consequence of risk A): in `An_article_printed_on_two_rows_...` the description wrapped over two rows is now Unverified. It is indistinguishable from R1, the decision the client accepted. The other two lines stay Verified.
- `prompt.txt` and golden `assemble.json`: no diff. No contract, API, schema or migration changes.
- Diff stat (tracked files): 4 files, +67 −15, plus the new test file and this handoff. Diff checked: no credential, port or real receipt data.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| Red first: `--filter ReceiptResidualRisk\|ReceiptAmountIntegrityRound` before the fix | .NET SDK 10.0.403, local | 1 | 6 failed / 33 passed (risk A 2, risk B 4; the detail controls already green) | console |
| `--filter ReceiptResidualRisk\|ReceiptAmountIntegrity\|AmountMatrix\|NativeLayoutGolden\|ReceiptSpatial` | same | 0 | 326 / 0 / 326 (AmountMatrix in the EV06c version, golden unchanged) | console |
| Reviewer probes copied for the run (ZzReviewProbes, ZzReviewProbes2, ZzReviewProbes4), then removed | same | 1 | base 7d8f2c3: 10 failed; after: 7 failed. Fixed Q2, Q2b, R1, N2c. Already failing on base and unchanged: Q2c (accepted, review through uncovered amount), N1b, N3a, N3c, R7, R8. New: N1a (promotion label above the description, now Unverified: accepted cost of risk A) | console |
| Full project without DB | same | 0 | 965 passed / 208 ignored / 1173 | console |
| Full project with DB (BBASKET_TEST_POSTGRES only in the test process, reserved database) | same + disposable Postgres | 0 | 1173 passed / 0 ignored / 1173 | console |

Note: a first full run used a stale DLL. While comparing against base I swapped the assembler in and back; the restore kept the backup's older timestamp, so MSBuild did not recompile. That run was discarded. I touched the file, rebuilt and re-ran: the results above.

## Blocchi/rischi
- **More Unverified (accepted by the client):** a description wrapped over two rows, or a promotion label cited above the description (N1a), is now Unverified. The owner attests.
- **Article name opening with a digit** (e.g. "7UP ...") on the amount's row reads as a detail row. Residual false Verified only if the claim also cites a described row above it.
- **Total adoption now always needs confirming payments.** A receipt whose payments are not cited, or that only prints a total, goes to review when the total is cited by its amount box alone. The total amount is kept.
- **Q2c:** a false total equal to both the cited lines and the cited payments is still adopted. Review happens through the uncited real-total amount, which does not name the article (accepted).
- Ownership released.

## Ripresa
Next step: coordinator review of the diff and commit on `fix/ev-residual-risks`; then integrate on `dev` as usual. Do not redo: probes Q/R/N (recorded above). Checklist: diff reviewed, tests recorded, secrets excluded, handoff persisted, coordinator notified. The subagent did not touch TASKBOARD or LATEST.
