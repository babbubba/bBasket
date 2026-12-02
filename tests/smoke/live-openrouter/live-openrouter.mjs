// OR08 live smoke: five specialists on synthetic inputs against an ISOLATED, already configured bBasket stack, with hard call and
// spend caps. Started only by Invoke-LiveOpenRouter.ps1 (which enforces -ConfirmSpend). Everything private (cookies, the account file)
// stays in this process; the OpenRouter key never reaches it: costs are read back by the stack itself (admin reconcile/key routes).
// Usage: node live-openrouter.mjs <config.json>
import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { buildFixtures } from './synthetic-fixtures.mjs';
import { capDecision, compareCosts, compareNutrition, compareReceiptDraft, compareTranscription, percentile } from './metrics.mjs';

const SPECIALISTS = ['ReceiptTranscriber', 'ReceiptExtractor', 'ProductResolver', 'MerchandiseClassifier', 'NutritionExtractor'];
// Smoke thresholds (what "usable" means for a first live look; the acceptance gate is decided by the owner on the report).
const THRESHOLDS = { transcriptionExactRate: 0.9, boxIou50Rate: 0.6, receiptAmountsRate: 1, headerFieldsRate: 0.8, nutrientsCorrectRate: 0.9 };

const config = JSON.parse(await readFile(process.argv[2], 'utf8'));
const { origin, accountFile, outDir, assignments, maxCalls, maxSpendUsd, runProbe = true, receiptRuns = 1, callsPerReceipt = 6,
  callsPerLabel = 2, settleSeconds = 20, jobTimeoutSeconds = 600, probeSpacingMs = 11_000, allowUsedStack = false, pollMs = 3000, retryMs = 15_000, nutritionTarget = null, label = 'run' } = config;
const account = JSON.parse(await readFile(accountFile, 'utf8'));
await mkdir(outDir, { recursive: true });

const api = '/api/v1';
const startedAt = new Date();
const report = {
  schema: 'bbasket-or08-live-report-v1', label, startedAt: startedAt.toISOString(), origin: new URL(origin).origin,
  limits: { maxCalls, maxSpendUsd }, assignments, thresholds: THRESHOLDS, steps: [], aborted: null, notes: [],
};
const step = (name, status, extra = {}) => {
  report.steps.push({ name, status, ...extra });
  console.log(`${status} ${name}${Object.keys(extra).length ? ' ' + JSON.stringify(extra) : ''}`);
};
const stop = reason => { report.aborted ??= reason; console.error(`ABORT ${reason}`); };

// ---- HTTP session (cookie jar + CSRF, as tests/smoke/compose-http.mjs) -------------------------------------------------------
const cookies = new Map();
async function request(path, options = {}) {
  const cookie = [...cookies].map(([name, value]) => `${name}=${value}`).join('; ');
  const response = await fetch(new URL(path, origin), { redirect: 'manual', signal: AbortSignal.timeout(60_000), ...options,
    headers: { ...(cookie && { cookie }), ...options.headers } });
  for (const header of response.headers.getSetCookie()) {
    const [name, value] = header.split(';', 1)[0].split('=');
    if (value) cookies.set(name, value); else cookies.delete(name);
  }
  return response;
}
const csrf = async () => (await (await request(`${api}/auth/csrf`)).json()).requestToken;
const unsafe = async (path, method, { headers = {}, body, json } = {}) => request(path, {
  method, headers: { 'X-CSRF-TOKEN': await csrf(), origin, ...(json !== undefined && { 'content-type': 'application/json' }), ...headers },
  body: json !== undefined ? JSON.stringify(json) : body,
});
const getJson = async path => {
  const response = await request(path, { headers: { accept: 'application/json' } });
  return { status: response.status, etag: response.headers.get('etag'), body: response.status === 200 ? await response.json() : null };
};

// ---- ledger, spend and caps --------------------------------------------------------------------------------------------------
let keyBefore = null;
async function ledger(since = new Date(startedAt.getTime() - 1000)) {
  const rows = [];
  let cursor = '';
  for (let page = 0; page < 20; page++) {
    const { status, body } = await getJson(`${api}/admin/ai/usage/calls?from=${encodeURIComponent(since.toISOString())}&limit=200&includeFake=false${cursor}`);
    if (status !== 200) throw new Error(`Usage ledger unavailable (${status}).`);
    rows.push(...body.items);
    if (!body.nextCursor) break;
    cursor = `&cursor=${encodeURIComponent(body.nextCursor)}`;
  }
  return rows;
}
async function keyStatus() {
  const { status, body } = await getJson(`${api}/admin/ai/usage/openrouter-key`);
  return status === 200 ? body : null;
}
async function reconcile() {
  const response = await unsafe(`${api}/admin/ai/usage/reconcile`, 'POST');
  return response.status === 200 ? await response.json() : { status: response.status };
}
async function spend() {
  const rows = (await ledger()).filter(row => row.provider === 'OpenRouter' && row.providerOutcome !== 'NotDispatched');
  const known = rows.filter(row => row.costUsd !== null);
  const ledgerUsd = known.reduce((sum, row) => sum + row.costUsd, 0);
  const key = await keyStatus();
  const keyDelta = key && keyBefore ? Math.max(0, key.usageUsd - keyBefore.usageUsd) : null;
  const avg = known.length ? ledgerUsd / known.length : 0;
  // Calls without a known cost may still have been billed: without the key delta count them at the dearest known call.
  const worst = known.reduce((max, row) => Math.max(max, row.costUsd), 0);
  const unknown = rows.length - known.length;
  const spendUsd = keyDelta !== null ? Math.max(ledgerUsd, keyDelta) : ledgerUsd + unknown * worst;
  return { calls: rows.length, spendUsd, ledgerUsd, keyDelta, unknown, avgCostPerCallUsd: avg };
}
async function guard(name, nextCalls) {
  const state = await spend();
  const decision = capDecision({ calls: state.calls, maxCalls, spendUsd: state.spendUsd, maxSpendUsd, nextCalls, avgCostPerCallUsd: state.avgCostPerCallUsd });
  if (!decision.ok) {
    stop(`${name}: ${decision.reason}`);
    return false;
  }
  step(`cap check before ${name}`, 'PASS', { calls: state.calls, spendUsd: Number(state.spendUsd.toFixed(8)), nextCalls });
  return true;
}

try {
  // ---- login and preflight ---------------------------------------------------------------------------------------------------
  const login = await unsafe(`${api}/auth/session`, 'POST', { json: { email: account.email, password: account.password } });
  if (login.status !== 204) throw new Error(`Login failed (${login.status}).`);
  step('login', 'PASS');
  const providers = await getJson(`${api}/admin/ai/providers`);
  const cloud = providers.body?.find(row => row.kind === 'OpenRouter');
  if (!cloud?.available) throw new Error('OpenRouter is not available in this stack (provider disabled or key missing).');
  step('openrouter provider available', 'PASS', { catalogStale: cloud.stale });
  keyBefore = await keyStatus();
  if (keyBefore) {
    step('key baseline', 'PASS', { usageUsd: keyBefore.usageUsd, limitUsd: keyBefore.limitUsd, limitRemainingUsd: keyBefore.limitRemainingUsd });
    if (keyBefore.limitUsd !== null && keyBefore.limitRemainingUsd !== null && keyBefore.limitRemainingUsd < maxSpendUsd) {
      report.notes.push(`The key's remaining limit (${keyBefore.limitRemainingUsd}) is below MaxSpendUsd (${maxSpendUsd}): the key limit will cap the run.`);
    }
  } else {
    step('key baseline', 'WARN', { reason: 'GET /key unavailable: spend is bounded by the ledger only (pessimistic for unknown-cost calls)' });
  }
  const earlier = (await ledger(new Date(startedAt.getTime() - 30 * 24 * 3600 * 1000))).filter(row => row.provider === 'OpenRouter');
  if (earlier.length > 0 && !allowUsedStack) throw new Error(`The stack already has ${earlier.length} cloud call(s) in the last 30 days: use a fresh isolated stack (or -AllowUsedStack for the second run of a pair): the caps and the key comparison assume a dedicated key.`);
  step(allowUsedStack ? 'used stack allowed (earlier calls are outside this run window)' : 'fresh isolated stack', earlier.length ? 'WARN' : 'PASS', { earlierCloudCalls: earlier.length });

  // ---- assignment of the five specialists --------------------------------------------------------------------------------------
  for (const specialist of SPECIALISTS) if (!assignments[specialist]) throw new Error(`No assignment for ${specialist}.`);
  let current = await getJson(`${api}/admin/ai/specialists`);
  for (const specialist of SPECIALISTS) {
    const { provider, model } = assignments[specialist];
    const response = await unsafe(`${api}/admin/ai/specialists/${specialist}`, 'PUT', { headers: { 'If-Match': current.etag }, json: { provider, model } });
    if (response.status !== 200) throw new Error(`Assigning ${specialist} failed (${response.status}${response.status === 422 ? ' incompatible model' : ''}).`);
    current = { etag: response.headers.get('etag'), body: await response.json() };
  }
  const applied = (await getJson(`${api}/admin/ai/specialists`)).body.selections;
  const mismatch = SPECIALISTS.filter(specialist => {
    const row = applied.find(item => item.specialist === specialist);
    return row?.provider !== assignments[specialist].provider || row?.model !== assignments[specialist].model;
  });
  if (mismatch.length) throw new Error(`Assignment not applied for: ${mismatch.join(', ')}.`);
  step('assign five specialists', 'PASS', { assignments: Object.fromEntries(SPECIALISTS.map(name => [name, `${assignments[name].provider}:${assignments[name].model}`])) });
  report.configurationVersion = current.body.version;

  // ---- optional probes (one billed call each, 10 s apart) -----------------------------------------------------------------------
  report.probes = [];
  if (runProbe) {
    for (const specialist of SPECIALISTS.filter(name => assignments[name].provider === 'OpenRouter')) {
      if (!await guard(`probe ${specialist}`, 1)) break;
      const response = await unsafe(`${api}/admin/ai/models/probe`, 'POST', { json: { specialist, provider: 'OpenRouter', model: assignments[specialist].model } });
      const body = response.status === 200 ? await response.json() : null;
      report.probes.push({ specialist, model: assignments[specialist].model, httpStatus: response.status, passed: body?.passed ?? false,
        failureCode: body?.failureCode ?? null, checks: body?.checks ?? [], costUsd: body?.costUsd ?? null, latencyMs: body?.latencyMs ?? null });
      step(`probe ${specialist}`, body?.passed ? 'PASS' : 'FAIL', { httpStatus: response.status, failureCode: body?.failureCode ?? null });
      if (!body?.passed) { stop(`probe ${specialist} did not pass: the model is not compatible, no point in paying for the documents`); break; }
      await delay(probeSpacingMs);
    }
  }

  // ---- synthetic inputs -----------------------------------------------------------------------------------------------------------
  const fixtures = report.aborted ? null : await buildFixtures(join(outDir, 'fixtures'));
  const receiptTruth = fixtures ? JSON.parse(await readFile(join(outDir, 'fixtures', 'synthetic-receipt.truth.json'), 'utf8')) : null;
  const labelTruth = fixtures ? JSON.parse(await readFile(join(outDir, 'fixtures', 'synthetic-label.truth.json'), 'utf8')) : null;
  report.receipts = [];

  // ---- receipts: transcriber, extractor, resolver, classifier ---------------------------------------------------------------------
  for (let run = 1; fixtures && run <= receiptRuns; run++) {
    if (!await guard(`receipt ${run}`, callsPerReceipt)) break;
    const image = await readFile(fixtures.receiptImage);
    const created = await unsafe(`${api}/receipt-uploads/`, 'POST', { headers: { 'Idempotency-Key': randomUUID() }, json: {} });
    if (created.status !== 201) throw new Error(`Receipt upload not opened (${created.status}).`);
    const staged = created.headers.get('location');
    const form = new FormData();
    form.append('file', new Blob([image], { type: 'image/png' }), 'synthetic-receipt.png');
    const uploaded = await unsafe(`${staged}/pages/0`, 'PUT', { headers: { 'If-Match': created.headers.get('etag') }, body: form });
    if (uploaded.status !== 204) throw new Error(`Receipt page not stored (${uploaded.status}).`);
    const completed = await unsafe(`${staged}/complete`, 'POST', { headers: { 'Idempotency-Key': randomUUID(), 'If-Match': uploaded.headers.get('etag') },
      json: { mode: 'Ai', pageHashes: [createHash('sha256').update(image).digest('hex')] } });
    if (completed.status !== 202) throw new Error(`Receipt not queued (${completed.status}).`);
    const { receiptId, draftId, jobId } = await completed.json();
    const t0 = Date.now();
    let job = null;
    for (; Date.now() - t0 < jobTimeoutSeconds * 1000; await delay(pollMs)) {
      job = (await getJson(`${api}/jobs/${jobId}`)).body;
      if (job && ['Succeeded', 'Failed', 'Cancelled'].includes(job.status)) break;
      // A running job cannot be stopped from here; the per-job call budget of the server bounds it. Stop waiting for more work.
      if ((await spend()).calls > maxCalls) { stop(`receipt ${run}: MaxCalls exceeded while the job was running`); break; }
    }
    const wallMs = Date.now() - t0;
    const result = { run, receiptId, jobStatus: job?.status ?? 'Unknown', errorCode: job?.errorCode ?? null, wallMs };
    if (job?.status === 'Succeeded') {
      const draftBase = `${api}/receipts/${receiptId}/drafts/${draftId}`;
      const draft = (await getJson(draftBase)).body;
      const extraction = (await getJson(`${draftBase}/extraction`)).body;
      const evidence = extraction.review?.evidence ?? [];
      const fragments = (extraction.fragments ?? []).filter(item => (item.pageIndex ?? 0) === 0)
        .sort((a, b) => a.sequence - b.sequence)
        .map(item => ({ text: item.rawText, box: evidence.find(row => row.fragmentId === item.id && row.originalBox)?.originalBox ?? null }));
      result.transcription = compareTranscription(receiptTruth.rows, fragments);
      result.draft = compareReceiptDraft(receiptTruth, draft);
      result.warningCodes = extraction.review?.warnings ?? [];
      result.coverageComplete = extraction.coverageComplete === true;
    }
    report.receipts.push(result);
    step(`receipt ${run} job`, job?.status === 'Succeeded' ? 'PASS' : 'FAIL', { jobStatus: result.jobStatus, errorCode: result.errorCode, wallMs });
    if (job?.status !== 'Succeeded' || report.aborted) break;
    if (!await guard(`after receipt ${run}`, 0)) break;
  }

  // ---- nutrition label ------------------------------------------------------------------------------------------------------------
  report.nutrition = null;
  if (!fixtures || report.aborted) {
    step('nutrition label', 'SKIPPED', { reason: 'run aborted before this leg' });
  } else if (!nutritionTarget?.productId && !nutritionTarget?.proposalId) {
    step('nutrition label', 'SKIPPED', { reason: 'no -NutritionProductId/-NutritionProposalId: NutritionExtractor was NOT exercised (the API needs a product or a private proposal as target)' });
    report.notes.push('NutritionExtractor not exercised: pass a synthetic product or proposal id of the isolated stack.');
  } else if (await guard('nutrition label', callsPerLabel)) {
    const form = new FormData();
    form.append('file', new Blob([await readFile(fixtures.labelImage)], { type: 'image/png' }), 'synthetic-label.png');
    if (nutritionTarget.productId) form.append('productId', nutritionTarget.productId); else form.append('proposalId', nutritionTarget.proposalId);
    const response = await unsafe(`${api}/nutrition/captures/photo`, 'POST', { headers: { 'Idempotency-Key': randomUUID() }, body: form });
    if (response.status !== 201) throw new Error(`Nutrition capture not created (${response.status}).`);
    const capture = await response.json();
    const t0 = Date.now();
    let view = null;
    for (; Date.now() - t0 < jobTimeoutSeconds * 1000; await delay(pollMs)) {
      view = (await getJson(`${api}/nutrition/captures/${capture.id}`)).body;
      if (view && !['Processing'].includes(view.extraction?.status ?? 'Processing')) break;
    }
    report.nutrition = { status: view?.extraction?.status ?? 'Unknown', error: view?.extraction?.error ?? null, wallMs: Date.now() - t0 };
    if (view?.extraction?.status === 'NeedsReview') report.nutrition.accuracy = compareNutrition(labelTruth, view.draft);
    step('nutrition label extraction', report.nutrition.status === 'NeedsReview' ? 'PASS' : 'FAIL', { status: report.nutrition.status, error: report.nutrition.error });
  }
} catch (error) {
  report.error = String(error.message ?? error);
  step('run', 'FAIL', { error: report.error });
}

// ---- settle, reconcile, compare ---------------------------------------------------------------------------------------------------
try {
  await delay(settleSeconds * 1000);
  report.reconcile = [];
  let rows = await ledger();
  for (let attempt = 0; attempt < 3; attempt++) {
    report.reconcile.push(await reconcile());
    rows = await ledger();
    const pending = rows.filter(row => row.provider === 'OpenRouter' && row.externalGenerationId && row.reconciledCostUsd === null);
    if (!pending.length) break;
    await delay(retryMs);
  }
  let keyAfter = await keyStatus();
  let keyDelta = keyAfter && keyBefore ? keyAfter.usageUsd - keyBefore.usageUsd : null;
  const ledgerCloud = rows.filter(row => row.provider === 'OpenRouter').reduce((sum, row) => sum + (row.costUsd ?? 0), 0);
  for (let attempt = 0; attempt < 3 && keyDelta !== null && keyDelta + 1e-6 < ledgerCloud; attempt++) {
    await delay(retryMs); // key usage lags the generations
    keyAfter = await keyStatus();
    keyDelta = keyAfter && keyBefore ? keyAfter.usageUsd - keyBefore.usageUsd : null;
  }
  report.key = { before: keyBefore, after: keyAfter };
  report.costs = compareCosts(rows, keyDelta);
  report.calls = rows.map(row => ({
    specialist: row.specialist, provider: row.provider, requestedModel: row.requestedModel, actualModel: row.actualModel, upstreamProvider: row.upstreamProvider,
    operationKind: row.operationKind, outcome: row.providerOutcome, validation: row.validationOutcome, finishReason: row.finishReason, errorCode: row.errorCode,
    inputTokens: row.inputTokens, outputTokens: row.outputTokens, reasoningTokens: row.reasoningTokens, cachedTokens: row.cachedTokens,
    cacheWriteTokens: row.cacheWriteTokens, costUsd: row.costUsd, costStatus: row.costStatus, reconciledCostUsd: row.reconciledCostUsd,
    costDiscrepancyUsd: row.costDiscrepancyUsd, latencyMs: row.latencyMs, hasGenerationId: Boolean(row.externalGenerationId),
  }));
  const group = key => Object.values(rows.reduce((acc, row) => {
    const id = key(row);
    const item = acc[id] ??= { key: id, calls: 0, failed: 0, inputTokens: 0, outputTokens: 0, reasoningTokens: 0, cachedTokens: 0, costUsd: 0, unknownCost: 0, latencies: [] };
    item.calls++;
    if (row.providerOutcome !== 'Succeeded' || row.validationOutcome !== 'Validated') item.failed++;
    item.inputTokens += row.inputTokens ?? 0; item.outputTokens += row.outputTokens ?? 0;
    item.reasoningTokens += row.reasoningTokens ?? 0; item.cachedTokens += row.cachedTokens ?? 0;
    if (row.costUsd === null) item.unknownCost++; else item.costUsd += row.costUsd;
    if (row.latencyMs !== null) item.latencies.push(row.latencyMs);
    return acc;
  }, {})).map(({ latencies, ...item }) => ({ ...item, costUsd: Number(item.costUsd.toFixed(12)), p50LatencyMs: percentile(latencies, 0.5), p95LatencyMs: percentile(latencies, 0.95) }));
  report.bySpecialist = group(row => `${row.specialist} (${row.provider}:${row.actualModel ?? row.requestedModel})`);
} catch (error) {
  report.reportError = String(error.message ?? error);
}

// ---- verdicts ----------------------------------------------------------------------------------------------------------------------
const verdicts = {};
const firstReceipt = report.receipts?.find(item => item.transcription);
if (firstReceipt) {
  const t = firstReceipt.transcription;
  verdicts.transcriptionText = t.exactRate >= THRESHOLDS.transcriptionExactRate ? 'PASS' : 'FAIL';
  verdicts.transcriptionBoxes = t.iou50 / Math.max(1, t.truthRows) >= THRESHOLDS.boxIou50Rate ? 'PASS' : 'FAIL';
  verdicts.receiptInterpretation = firstReceipt.draft.amountsFound / Math.max(1, firstReceipt.draft.amountsExpected) >= THRESHOLDS.receiptAmountsRate
    && firstReceipt.draft.headerCorrect / firstReceipt.draft.headerExpected >= THRESHOLDS.headerFieldsRate ? 'PASS' : 'FAIL';
} else verdicts.transcriptionText = verdicts.transcriptionBoxes = verdicts.receiptInterpretation = 'NOT RUN';
verdicts.nutrition = report.nutrition?.accuracy
  ? report.nutrition.accuracy.nutrientsCorrect / report.nutrition.accuracy.nutrientsExpected >= THRESHOLDS.nutrientsCorrectRate ? 'PASS' : 'FAIL'
  : 'NOT RUN';
verdicts.costLedgerVsGeneration = report.costs?.verdicts.ledgerVsGeneration ?? 'NOT RUN';
verdicts.costLedgerVsKey = report.costs?.verdicts.ledgerVsKey ?? 'NOT RUN';
verdicts.capsRespected = report.aborted ? 'ABORTED' : 'PASS';
report.verdicts = verdicts;
report.finishedAt = new Date().toISOString();

await writeFile(join(outDir, 'report.json'), JSON.stringify(report, null, 2));
const lines = [
  `# OR08 live smoke report (${label})`, '',
  `Started ${report.startedAt}, finished ${report.finishedAt}. Limits: ${maxCalls} calls, ${maxSpendUsd} USD. ${report.aborted ? `**ABORTED: ${report.aborted}**` : 'Caps respected.'}`,
  report.error ? `\nError: ${report.error}` : '', '', '## Assignments', '',
  ...SPECIALISTS.map(name => `- ${name}: ${assignments[name].provider}:${assignments[name].model}`), '', '## Verdicts', '',
  ...Object.entries(verdicts).map(([name, value]) => `- ${name}: **${value}**`), '',
  '## Costs', '', '```json', JSON.stringify(report.costs ?? null, null, 2), '```', '',
  '## By specialist and model', '', '```json', JSON.stringify(report.bySpecialist ?? null, null, 2), '```', '',
  '## Accuracy against the synthetic truth', '', '```json', JSON.stringify({ receipts: report.receipts, nutrition: report.nutrition }, null, 2), '```', '',
  '## Notes', '', ...(report.notes.length ? report.notes.map(note => `- ${note}`) : ['- none']), '',
  'No key, cookie, password or raw model output is stored in this report.',
];
await writeFile(join(outDir, 'report.md'), lines.join('\n'));
console.log(`Report written to ${join(outDir, 'report.json')} and report.md`);
console.log('VERDICTS', JSON.stringify(verdicts));
const failed = Object.values(verdicts).includes('FAIL') || Boolean(report.error) || Boolean(report.aborted);
process.exitCode = failed ? 1 : 0;
