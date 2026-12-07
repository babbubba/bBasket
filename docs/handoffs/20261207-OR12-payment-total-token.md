# Handoff OR12 / payment dropped as TokenAlreadyUsed / subagent

- Timestamp UTC: 2026-12-07
- Parent session ID / task packet path: OR12 coordinator, message "payment-total-token (user-approved fix)"
- Handoff file destination and transfer to coordinator (source + canonical path): `docs/handoffs/20261207-OR12-payment-total-token.md` on branch `fix/payment-total-token` (worktree `.claude/worktrees/agent-a09ea79faa7085cd6`)
- Active lock paths / claimed UTC: `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`, `tests/bBasket.Api.Tests/ReceiptReferenceAssemblerTests.cs`; released with this handoff
- Autore/role (coordinator/subagent): subagent (backend)
- Requested / actual model ID and effort (Unknown if not exposed), profile, routing reason: actual claude-opus-5-5, effort Unknown; routing chosen by the coordinator
- Escalation (prior attempts, cause, next model) / delegation count: none / 0
- Usage metrics if exposed: NOT AVAILABLE
- Branch/worktree, start HEAD, end HEAD (or uncommitted diff): `fix/payment-total-token` from `36f3efd` (origin/dev); end HEAD = the commit carrying this handoff (see `git log`)
- Assigned task, R IDs, gate, owner: OR12 follow-up, payment of the synthetic receipt dropped with `TokenAlreadyUsed`; no gate; owner coordinator
- Stato proposto (DONE candidate / REVIEW / BLOCKED / INCOMPLETE): REVIEW
- Handoff precedenti consultati: `LATEST.md` (OR12 checkpoint), evidence `docs/evidence/20261207-OR-reasoning-controlled-test.md`
- Spec/ADR e versione consultate: ADR-36 (including EVR3 closure of residual risks), `ReceiptReferenceAssembler` and `PaymentLabel`

## Scope e risultato
Goal: keep the electronic payment, never use one printed token for two economic claims, no false quadrature, no relaxed safety rule.
Non-scope: prompts, contracts, schemas, model configuration, migrations, frontend (none touched).

**Root cause (verified by offline replay, no AI call).** Both runs (OpenRouter qwen3.8-flash, Sparky Qwen3.5) name the money token
of the payment row `L22 "PAGAMENTO ELETTRONICO 24,49"` (`N29`) both as the total fact and as the amount of the `AppliedPayment`
event. Facts are resolved before events, so the total consumed `N29` and the payment was dropped (`DroppedEvent`,
`TokenAlreadyUsed`). Shapes: OpenRouter `total = {refs:[L20,L22,L23], token:N29}`; Sparky `total = {refs:[L22], token:N29}` with
`L20` cited as `Info`.

**Correction to the coordinator diagnosis.** In the canonical evidence (identical in both runs: same transcription) `L20` is
`"TOTALE COMPLESSIVO"` with **no amount**: the transcriber returned it as a `title` block `[78, 413, 450, 451]` (width 0.372)
without the printed `24,49`. There is no unused total-row token to bind to. The only other `24,49` is `N30` on
`L23 "IMPORTO PAGATO 24,49"`, the amount paid repeated: binding the total to it would rebuild the total from the payment, which
ADR-36/EVR3 and the assembler forbid ("a total rebuilt from the lines or the payments would make the ledger agree with itself").

**Fix (deterministic, conservative).**
1. `PaymentRowToken`: when the token the total names is a money token printed on a row whose own label names exactly one payment
   method and no total (`PaymentLabel.MethodOf` != null, new `PaymentLabel.NamesTotal` false), and an `AppliedPayment` or
   `Tendered` event of the answer names that token and cites its row, the token belongs to the payment. The total does not take it.
2. The total then takes, in order: (a) `TotalRowToken`: the single money token printed on its own cited total-labelled rows (label
   names a total, no payment method, no event cites the row), unused and of the same value the interpreter named (warning
   `AmountFromCitedFragment`, already mapped in the UI); (b) the existing label-only recovery (`pendingTotal` + `RowAmount`: verified
   visual row or adjacent amount-only row) when its other cited rows print no amount; (c) otherwise `DroppedField/Total` with reason
   `TokenAlreadyUsed` (already mapped in the UI) and `MissingFact:Total`. Never a value invented, never `IMPORTO PAGATO`.
3. `statedTotal` (EVR3 confirmation used for payment label adoption) ignores a total token that is a payment's own amount: a
   payment never confirms a total read from itself.
4. Unchanged (today's behaviour): a row naming both a total and a method (`"TOTALE CARTA 3,39"`), a payment cited by an amount box
   without label, a total token no payment names.

**Acceptance.**
- Payment kept in both runs: PASS (replay, Card 24.49 on L22).
- One printed token per economic claim, no tautological quadrature: PASS (unit tests and replay; the total never takes N29 or N30).
- Ambiguous cases keep review: PASS (`TOTALE CARTA` row and different-valued total row tests).
- Draft no longer Incomplete because of the payment: PASS for the payment. The OpenRouter draft is still Incomplete, legitimately:
  the printed total amount is absent from the evidence (see below). With the total amount read (counterfactual replay) it is
  `Completed` with total, lines and payment reconciled on three distinct printed tokens.

## Modifiche
- `src/backend/bBasket.Infrastructure/Extraction/ReceiptReferenceAssembler.cs`: total branch in the fact loop, local functions
  `PaymentRowToken` and `TotalRowToken`, `statedTotal` guard, `PaymentLabel.NamesTotal` (`\b(TOTAL[EI]?|TOT)\b`).
- `tests/bBasket.Api.Tests/ReceiptReferenceAssemblerTests.cs`: synthetic footer (fictional store, invented amounts) and 5 test
  cases: total bound to its own row with the payment kept and lines/total/payment reconciled; observed shape (total row without
  amount) in both citation forms keeps the payment and reports the total; total row printing another value is not taken; a row
  naming total and method keeps today's behaviour. 4 of 5 fail on the code before the fix; the `TOTALE CARTA` case passes on both
  (it pins today's behaviour).
- No contract, schema, prompt, migration, OpenAPI or frontend change. No new warning or anomaly code.

## Test ed evidenze
| Comando/ID test | Ambiente/versione | Exit code | Esito | Evidenza |
|---|---|---|---|---|
| `dotnet test tests/bBasket.Api.Tests --filter FullyQualifiedName~ReceiptReferenceAssemblerTests` | .NET 10 local | 0 | 27/27 | new tests included |
| same filter on the code before the fix (patch reverted temporarily) | .NET 10 local | 1 | 4 failed / 23 | new tests catch the defect |
| `dotnet test ... --filter` ReceiptReferenceAssembler, Extraction namespace, ReceiptExtraction, ReceiptEvidence, ReceiptLedger, ReceiptPublication, EvOpsReview, AmountAttestation, ReceiptLayout | .NET 10, PostgreSQL test DB (`BBASKET_TEST_POSTGRES`) | 0 | 506/506 | |
| full `dotnet test tests/bBasket.Api.Tests` | .NET 10, PostgreSQL test DB | 0 | 1228/1228 (includes the temporary replay test, a no-op without its env variable) | |
| Offline replay of `or-rev7` and `sparky-rev8` (temporary test reading the private diagnostics, never committed) | fake/offline, no AI call | 0 | see table below | |

Offline replay (assembler level; outcome = mapper rule: Incomplete when coverage incomplete or any anomaly):

| Run | Outcome | Payments | Printed total (evidence) | Computed due | Anomalies | Warnings |
|---|---|---|---|---|---|---|
| OR before | Incomplete | 0 | 24.49 (L22, payment row) | 24.49 | DroppedEvent/AppliedPayment/TokenAlreadyUsed | AmountAssociationUnverified, DroppedReference, TileReadDisagreement |
| OR after | Incomplete | 1 (Card 24.49, L22) | null | 24.49 | DroppedField/Total/TokenAlreadyUsed [L20,L22,L23] | + MissingFact:Total |
| OR counterfactual (total amount read on L20) | Completed | 1 (Card 24.49) | 24.49 (L20) | 24.49 | none | AmountAssociationUnverified, AmountFromCitedFragment, TileReadDisagreement |
| Sparky before | Incomplete | 0 | 24.49 (L22) | 24.49 | UnreadAmount L10, UnreadAmount L12, DroppedEvent/AppliedPayment | AmountAssociationUnverified, DroppedReference, LineAmountMissing, TileReadDisagreement |
| Sparky after | Incomplete | 1 (Card 24.49, L22) | null | 24.49 | DroppedField/Total [L22], UnreadAmount L10, UnreadAmount L12 | + MissingFact:Total |

The replay reproduces the live `assembled.json` of both runs exactly before the fix.

**What still keeps the drafts Incomplete (not relaxed).**
- Both: `DroppedField/Total` + `MissingFact:Total`, because the printed total amount was never transcribed (layout/transcriber loss
  on the `title` block). Legitimate: the ledger would in any case raise `MissingTotal` (Required). Not caused by the payment
  handling; rebuilding it from the payment or `IMPORTO PAGATO` is forbidden.
- Sparky only: `UnreadAmount` on L10 `YOGURT BIANCO 4X125G` and L12 `MELE GOLDEN`: the interpreter cited the description rows and
  their detail rows (`2 X 0,89 1,78`, `1,234 KG X 2,49 €/KG 3,07`) as separate items. Legitimate (interpreter error).
- Warnings only (do not make the draft Incomplete): `TileReadDisagreement` on L13/L14/L15 (two tile reads disagree) makes the lines
  L12+L13 and L14 `Unverified` (`AmountAssociationUnverified`, `EconomicReadConflict` rule): they stay out of shared prices until
  attested. Legitimate ADR-36 rule.

## Blocchi/rischi
- The real receipt prints `24,49` on the total row; the evidence lacks it. Improving the transcription of `title` blocks (or the
  refiner) is a separate task (transcriber/layout, not assembler).
- `PaymentLabel.NamesTotal` is vocabulary (Italian/English total words), used only as a guard that makes the new rule fire less.
- Residual: a payment row whose label names a method and no total, cited by both the total and a payment, now always leaves the
  token to the payment; if the interpreter misread a true total row as a payment, the receipt goes to review (total missing) instead
  of losing the payment. No amount is ever counted twice.
- Ownership released. No push, no merge (not authorised).

## Ripresa
- Coordinator: review the diff on `fix/payment-total-token`, integrate on `dev` if accepted, update TASKBOARD/LATEST.
- Optional next task: transcriber/layout loss of the amount on a `title` row ("TOTALE COMPLESSIVO" without `24,49`).
- Do NOT bind the total to `IMPORTO PAGATO` or to the payment token: that would be a self-confirming quadrature (ADR-36/EVR3).
- Checklist: diff reviewed, tests recorded, secrets excluded (synthetic data only, private diagnostics not copied), handoff
  persisted, coordinator notified via report.
