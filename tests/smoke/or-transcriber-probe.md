# OpenRouter transcriber live probe (manual, NOT run in CI)

Purpose: check, once, that a cloud VLM answers the `receipt-layout-json-v1` contract on ONE synthetic tile (task OR08).

## Preconditions (all mandatory)
- Explicit written authorization from the owner for a paid cloud call, naming the model slug.
- Synthetic image only (invented receipt text with a table, e.g. header + 3 rows + total). Never a real receipt or photo.
- The OpenRouter key stays in the server-side secret store / environment of the private deployment. Never put it in this repo, a script argument, a log or chat.
- Pin: provider `OpenRouter`, transcriber contract version `receipt-layout-json-v1` (derived server-side by `AiContracts.VersionFor`).

## Steps
1. Start the private deployment with the OpenRouter provider enabled and the key configured server-side.
2. In the admin AI panel, select the model for `ReceiptTranscriber` (provider OpenRouter); save the revision.
3. Submit the synthetic receipt as a draft; the job reads it in exactly one tile (one transcriber call plus one interpreter call).
4. Check, without recording raw model output outside the private environment:
   - the answer validates against `Ai/Schemas/receipt-layout-json-v1.json` (no `InvalidSchema` / `MalformedOutput` in the job log);
   - every printed row appears, in order, text untouched (prices, signs, abbreviations);
   - table rows carry cells in column order, empty cells as `""`;
   - boxes are plausible (or null); all boxes are `Estimated` and the refiner may snap them;
   - `incomplete` is false for the clean synthetic tile;
   - usage ledger shows one transcriber call, no automatic retry with the native format.
5. Record PASS/FAIL with model slug, date and counts only (no keys, no raw output) in the OR08 handoff.

## Not allowed
Running this from CI, from a unit test, with real receipts, with an unnamed model, or without the authorization above.
