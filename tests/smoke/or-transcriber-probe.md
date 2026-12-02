# OpenRouter live probe and smoke (manual, NOT run in CI)

Task OR08. Two manual procedures, both PAID, both blocked until the owner authorizes the spend:

1. **Probe** (one tiny call per selected model): does the model honour `response_format` and see images for its specialist.
2. **Live smoke** (`tests/smoke/live-openrouter/`): the five specialists on synthetic inputs, all-cloud and mixed Sparky/OpenRouter, with hard caps, cost comparison and accuracy against synthetic truth.

Neither runs from CI, a unit test, with real receipts or labels, with an unnamed model, or without the authorization below.

## Preconditions (all mandatory)
- Explicit written authorization from the owner for a paid cloud run, naming the model slug of every specialist, the maximum number of calls and the maximum spend.
- A **dedicated** OpenRouter key for this test, with a spend limit set at OpenRouter (the hard cap; the script caps are a second line). Dedicated, so the `/key` consumption comparison is not polluted by other apps.
- Synthetic inputs only. The smoke generates them (invented merchant, products, amounts, nutrition values); never a real receipt or photo.
- The key stays in a file outside the repository that is only mounted as a Docker secret (`Ai__OpenRouter__ApiKey`). Never put it in the repo, a script argument, a log, a report or chat. The scripts refuse parameters that look like a key and never read the key file.
- An **isolated** stack (own Compose project, own database). By default the script refuses a stack that already has cloud calls in the last 30 days (`-AllowUsedStack` for the second run of a pair).

## 1. Probe (admin API, one call per model)
`POST /api/v1/admin/ai/models/probe` with `{ "specialist": "...", "provider": "OpenRouter", "model": "vendor/model" }` (admin, CSRF). It validates the selection like saving it (slug, fresh catalog, model listed, not incompatible), then makes ONE call through the production request path (the pin's `response_format`, fixed provider policy `allow_fallbacks=false`, `require_parameters`, `zdr`, `data_collection=deny`):
- text specialists: the model must answer the schema `{ok:true, word:"basket"}`;
- vision specialists (ReceiptTranscriber, NutritionExtractor): one synthetic 96x96 solid red PNG, the model must answer `{ok:true, color:"red"}`.

Result: `passed`, `failureCode` (`Unavailable` = the provider refused the request, e.g. no endpoint supports the parameters; `Truncated`; `MalformedOutput`; `InvalidSchema`; `WrongAnswer`), `checks[]`, `actualModel`, tokens, `costUsd` (provider-reported, null if absent), `latencyMs`, `generationId`. No retry, no fallback to another model; local providers are refused (422). One probe at a time and one every 10 s (429 otherwise); the local monthly budget applies (409 `budget_exceeded`). The call is recorded in the usage ledger as `Probe`. A passing probe proves capability, not extraction quality.

## 2. Live smoke
### Start the isolated stack (nothing paid runs)
```powershell
./tests/smoke/live-openrouter/Start-LiveStack.ps1 -OpenRouterKeyFile <key file, one line> -Scratch <empty temp dir> [-SparkyProfileDirectory <dir with sparky.env + sparky-api-key>]
```
It prints `PROJECT`, `ACCOUNT`, `ORIGIN` and the root CA path. The Sparky profile is only for the mixed run. Teardown at the end: `docker compose --project-name <PROJECT> down --volumes --remove-orphans`, then delete the scratch folder (and the key file if it was a copy).

### Run (PAID)
```powershell
$env:NODE_EXTRA_CA_CERTS = '<SECRETS>/tls-root.pem'
./tests/smoke/live-openrouter/Invoke-LiveOpenRouter.ps1 -Origin <ORIGIN> -AccountFile <ACCOUNT> `
  -Assign ReceiptTranscriber=OpenRouter:<vision slug>,ReceiptExtractor=OpenRouter:<text slug>,ProductResolver=OpenRouter:<text slug>,MerchandiseClassifier=OpenRouter:<text slug>,NutritionExtractor=OpenRouter:<vision slug> `
  -MaxCalls 20 -MaxSpendUsd 0.50 -ConfirmSpend -NutritionProductId <synthetic product guid> -OutDir <folder outside the repo>
```
- `-Origin`, `-AccountFile`, `-Assign` (all five specialists), `-MaxCalls`, `-MaxSpendUsd` and `-ConfirmSpend` are mandatory; without `-ConfirmSpend` nothing starts. The origin must be local https (isolated stack); the report and account file must be outside the repository.
- **Mixed run**: assign some specialists to `Sparky:<alias>` (server alias, no cost) and the others to `OpenRouter:<slug>`; the report label becomes `mixed-N-of-5-cloud`. Do the all-cloud and the mixed run as two invocations (the second with a new `-OutDir` and `-AllowUsedStack`); each run measures only its own window.
- Nutrition needs a target the API accepts: a verified product or a private proposal of the synthetic account (`-NutritionProductId` or `-NutritionProposalId`). Without it the NutritionExtractor leg is reported `SKIPPED` and the run is incomplete for OR-G2/G3.
- `-SkipProbe` skips the probes (each one is a billed call). `-ReceiptRuns` (1-3) repeats the synthetic receipt.

### What it does
1. Logs in, checks OpenRouter is available, reads the key baseline (`GET /api/v1/admin/ai/usage/openrouter-key`, answered by the stack from OpenRouter `GET /key`), assigns the five specialists and verifies the stored selections.
2. Probes each OpenRouter assignment (stops if one fails: no point paying for documents the model cannot serve).
3. Generates a synthetic receipt and a synthetic nutrition label (headless Chrome, truth boxes measured; `BBASKET_SMOKE_CHROME` overrides the browser path) and uploads them through the real pipeline (receipt: transcriber, extractor, resolver, classifier; label: nutrition extractor).
4. **Caps**: before every billable step it re-reads the usage ledger and the key consumption and aborts if calls or spend already exceed the caps, or if the next step (estimated calls, average cost per call) would. Spend is the larger of the ledger and the key delta; when the key is unreadable, unknown-cost calls count at the dearest known call. A document is the smallest unit: one document can use its own few calls beyond a nearly exhausted cap; the per-job call budget of the server bounds it and the OpenRouter key limit is the hard stop.
5. Settles, asks the stack to reconcile (`POST /api/v1/admin/ai/usage/reconcile`: `GET /generation` per generation id, never overwriting a reported cost), re-reads the key consumption and compares.

### Report (`report.json`, `report.md` in `-OutDir`)
No key, cookie, password or raw model output. Per call: specialist, requested/actual model, upstream provider, input/output/reasoning/cached/cache-write tokens, cost and status, reconciled cost, latency, validation. Per specialist and model: calls, tokens, cost, p50/p95 latency. Probe results, and:
- `costLedgerVsGeneration`: local `usage.cost` against `/generation` per call (`FAIL` on any difference, `INCONCLUSIVE` while some generations are not found);
- `costLedgerVsKey`: local sum against the key consumption delta (`INCONCLUSIVE` when `/key` is unreadable);
- accuracy against the synthetic truth: transcription (exact rows, similarity, printed amounts preserved), boxes (IoU 0.5/0.75), receipt header and amounts, nutrition values per nutrient. Verdicts use the smoke thresholds printed in the report; they are not the acceptance gate, the owner decides on the evidence;
- `capsRespected`: `PASS` or `ABORTED` with the reason. The exit code is 1 for any `FAIL`, error or abort.

### Record in the OR08 handoff
PASS/FAIL per verdict with model slugs, date, call counts and totals only (no keys, no raw output), for the all-cloud and the mixed run. The owner then decides OR-G2/G3/G4.

## 3. Transcriber single-tile check (original OR08 checklist, still valid)
After assigning a model to `ReceiptTranscriber` (provider OpenRouter, contract `receipt-layout-json-v1`, derived server-side by `AiContracts.VersionFor`), submit the synthetic receipt as a draft; the job reads it in exactly one tile (one transcriber call plus one interpreter call). Check, without recording raw model output outside the private environment:
- the answer validates against `Ai/Schemas/receipt-layout-json-v1.json` (no `InvalidSchema` / `MalformedOutput` in the job log);
- every printed row appears, in order, text untouched (prices, signs, abbreviations);
- table rows carry cells in column order, empty cells as `""`;
- boxes are plausible (or null); all boxes are `Estimated` and the refiner may snap them;
- `incomplete` is false for the clean synthetic tile;
- the usage ledger shows one transcriber call, no automatic retry with the native format.

## Offline checks (no key, no network, free)
`node --test tests/smoke/live-openrouter` runs the metrics tests and drives the script against an in-process fake API (cap aborts and a cost mismatch included; needs a local Chrome). `dotnet test tests/bBasket.Api.Tests --filter "OpenRouter|AiUsage"` covers the probe, the `GET /generation` and `GET /key` readers and the reconciliation with stub HTTP handlers.

## Not allowed
Running any of this from CI, from a unit test, with real receipts, with an unnamed model, with a shared key, or without the authorization above.
