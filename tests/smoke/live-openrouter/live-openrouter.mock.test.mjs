// Drives live-openrouter.mjs against an in-process FAKE bBasket API (no OpenRouter, no network beyond localhost, no spend).
// Needs a local Chrome/Chromium for the synthetic images (BBASKET_SMOKE_CHROME); skipped when none is found.
// node --test tests/smoke/live-openrouter
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

const chromeAvailable = [process.env.BBASKET_SMOKE_CHROME, 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe', '/usr/bin/google-chrome', '/usr/bin/chromium',
  '/usr/bin/chromium-browser', '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'].some(path => path && existsSync(path));
const script = fileURLToPath(new URL('./live-openrouter.mjs', import.meta.url));
const SPECIALISTS = ['ReceiptTranscriber', 'ReceiptExtractor', 'ProductResolver', 'MerchandiseClassifier', 'NutritionExtractor'];

/** Minimal fake of the routes the script uses. Every billable call adds one 0.001 USD ledger row. */
async function fakeStack({ outDir, costDrift = 0 }) {
  const state = { rows: [], keyUsage: 10, uploads: 0, probes: 0, selections: {}, version: 1, reconciles: 0 };
  const bill = (specialist, kind = 'ReceiptJob') => {
    state.rows.push({ id: String(state.rows.length), operationKind: kind, specialist, provider: 'OpenRouter', requestedModel: 'vendor/model', actualModel: 'vendor/model',
      upstreamProvider: 'Up', providerOutcome: 'Succeeded', validationOutcome: 'Validated', costUsd: 0.001, costStatus: 'Reported',
      externalGenerationId: `gen-${state.rows.length}`, reconciledCostUsd: null, inputTokens: 100, outputTokens: 10, reasoningTokens: 0, cachedTokens: 0,
      cacheWriteTokens: 0, latencyMs: 1200, startedAt: new Date().toISOString() });
    state.keyUsage += 0.001 + costDrift;
  };
  const server = createServer(async (request, response) => {
    const url = new URL(request.url, 'http://x');
    const chunks = [];
    for await (const chunk of request) chunks.push(chunk);
    const body = Buffer.concat(chunks);
    const send = (status, value, headers = {}) => {
      response.writeHead(status, { 'content-type': 'application/json', ...headers });
      response.end(value === undefined ? undefined : JSON.stringify(value));
    };
    const path = url.pathname.replace('/api/v1', '');
    if (path === '/auth/csrf') return send(200, { requestToken: 't' });
    if (path === '/auth/session') return send(204);
    if (path === '/admin/ai/providers') return send(200, [{ kind: 'OpenRouter', available: true, stale: false }]);
    if (path === '/admin/ai/specialists' && request.method === 'GET') {
      return send(200, { version: state.version, selections: SPECIALISTS.map(name => ({ specialist: name, ...(state.selections[name] ?? {}) })) }, { etag: `"${state.version}"` });
    }
    if (path.startsWith('/admin/ai/specialists/')) {
      state.selections[path.split('/').pop()] = JSON.parse(body.toString());
      state.version++;
      return send(200, { version: state.version, selections: [] }, { etag: `"${state.version}"` });
    }
    if (path === '/admin/ai/models/probe') {
      state.probes++;
      bill(JSON.parse(body.toString()).specialist, 'Probe');
      return send(200, { passed: true, failureCode: null, checks: [{ name: 'valid_json', passed: true }], costUsd: 0.001, latencyMs: 900 });
    }
    if (path === '/admin/ai/usage/calls') return send(200, { items: state.rows, nextCursor: null });
    if (path === '/admin/ai/usage/openrouter-key') return send(200, { usageUsd: state.keyUsage, limitUsd: 5, limitRemainingUsd: 5 - state.keyUsage });
    if (path === '/admin/ai/usage/reconcile') {
      state.reconciles++;
      for (const row of state.rows) row.reconciledCostUsd = row.costUsd + costDrift;
      return send(200, { examined: state.rows.length });
    }
    if (path === '/receipt-uploads/') return send(201, {}, { location: '/api/v1/receipt-uploads/u1', etag: '"1"' });
    if (path === '/receipt-uploads/u1/pages/0') return send(204, undefined, { etag: '"2"' });
    if (path === '/receipt-uploads/u1/complete') {
      state.uploads++;
      for (const name of ['ReceiptTranscriber', 'ReceiptExtractor', 'ProductResolver']) bill(name);
      return send(202, { receiptId: 'rc1', draftId: 'd1', jobId: 'j1' });
    }
    if (path === '/jobs/j1') return send(200, { status: 'Succeeded' });
    if (path === '/receipts/rc1/drafts/d1') {
      return send(200, { header: { merchantName: 'SUPERMERCATO PROVA SRL', purchaseDate: '2026-11-12', declaredTotal: '6.55', currency: 'EUR', receiptNumber: '0042-0123' },
        lines: ['1.29', '2.40', '1.96', '1.10', '-0.20'].map(lineAmount => ({ lineAmount })) });
    }
    if (path === '/receipts/rc1/drafts/d1/extraction') {
      const truth = JSON.parse(await readFile(join(outDir, 'fixtures', 'synthetic-receipt.truth.json'), 'utf8'));
      const fragments = truth.rows.map((row, index) => ({ id: `f${index}`, sequence: index, pageIndex: 0, rawText: row.text }));
      const evidence = truth.rows.map((row, index) => ({ fragmentId: `f${index}`, readStatus: 'Exact', originalBox: row.box }));
      return send(200, { coverageComplete: true, review: { warnings: [], evidence }, fragments });
    }
    return send(404, {});
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  return { state, origin: `http://127.0.0.1:${server.address().port}`, close: () => new Promise(resolve => server.close(resolve)) };
}

async function run(overrides) {
  const outDir = await mkdtemp(join(tmpdir(), 'bbasket-or08-mock-'));
  const stack = await fakeStack({ outDir, costDrift: overrides.costDrift });
  const accountFile = join(outDir, 'account.json');
  await writeFile(accountFile, JSON.stringify({ email: 'a@x.invalid', password: 'not-a-real-password' }));
  const configFile = join(outDir, 'config.json');
  await writeFile(configFile, JSON.stringify({
    origin: stack.origin, accountFile, outDir, label: 'mock', maxCalls: 50, maxSpendUsd: 1, runProbe: false, settleSeconds: 0, probeSpacingMs: 5, pollMs: 5,
    retryMs: 5, assignments: Object.fromEntries(SPECIALISTS.map(name => [name, { provider: 'OpenRouter', model: 'vendor/model' }])), ...overrides.config,
  }));
  const child = spawn(process.execPath, [script, configFile], { stdio: ['ignore', 'pipe', 'pipe'] });
  let output = '';
  child.stdout.on('data', chunk => output += chunk);
  child.stderr.on('data', chunk => output += chunk);
  const code = await new Promise(resolve => child.on('close', resolve));
  const report = JSON.parse(await readFile(join(outDir, 'report.json'), 'utf8'));
  const markdown = await readFile(join(outDir, 'report.md'), 'utf8');
  await stack.close();
  return { code, output, report, markdown, state: stack.state, cleanup: () => rm(outDir, { recursive: true, force: true }) };
}

test('happy path: five assignments, a receipt, costs reconciled and compared, report without secrets', { skip: !chromeAvailable, timeout: 120_000 }, async () => {
  const result = await run({});
  try {
    assert.equal(result.code, 0, result.output);
    assert.equal(result.report.aborted, null);
    assert.deepEqual(Object.keys(result.state.selections).sort(), [...SPECIALISTS].sort());
    assert.equal(result.state.uploads, 1);
    const { verdicts } = result.report;
    assert.equal(verdicts.transcriptionText, 'PASS');
    assert.equal(verdicts.transcriptionBoxes, 'PASS');
    assert.equal(verdicts.receiptInterpretation, 'PASS');
    assert.equal(verdicts.costLedgerVsGeneration, 'PASS');
    assert.equal(verdicts.costLedgerVsKey, 'PASS');
    assert.equal(verdicts.nutrition, 'NOT RUN');
    assert.ok(result.report.steps.some(item => item.name === 'nutrition label' && item.status === 'SKIPPED'));
    assert.equal(result.report.costs.cloudCalls, 3);
    assert.ok(Math.abs(result.report.costs.ledgerUsd - 0.003) < 1e-9);
    assert.doesNotMatch(result.markdown + JSON.stringify(result.report), /not-a-real-password|sk-or|Bearer/u);
  } finally { await result.cleanup(); }
});

test('a cost that differs from /generation fails the comparison and is reported, not hidden', { skip: !chromeAvailable, timeout: 120_000 }, async () => {
  const result = await run({ costDrift: 0.0005 });
  try {
    assert.equal(result.report.verdicts.costLedgerVsGeneration, 'FAIL');
    assert.equal(result.report.costs.generationDifferences.length, 3);
    assert.equal(result.code, 1);
  } finally { await result.cleanup(); }
});

test('MaxCalls aborts before the next billable step and no document is uploaded', { skip: !chromeAvailable, timeout: 120_000 }, async () => {
  const result = await run({ config: { runProbe: true, maxCalls: 2 } });
  try {
    assert.equal(result.code, 1);
    assert.match(result.report.aborted, /MaxCalls/);
    assert.equal(result.state.probes, 2);
    assert.equal(result.state.uploads, 0);
    assert.equal(result.report.verdicts.capsRespected, 'ABORTED');
  } finally { await result.cleanup(); }
});

test('MaxSpendUsd aborts once the spend is reached', { skip: !chromeAvailable, timeout: 120_000 }, async () => {
  const result = await run({ config: { runProbe: true, maxSpendUsd: 0.0015 } });
  try {
    assert.equal(result.code, 1);
    assert.match(result.report.aborted, /MaxSpendUsd/);
    assert.equal(result.state.uploads, 0);
    assert.ok(result.state.probes <= 2);
  } finally { await result.cleanup(); }
});
