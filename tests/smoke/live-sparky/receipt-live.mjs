import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { extname } from 'node:path';
import { createInterface } from 'node:readline/promises';
import { pathToFileURL } from 'node:url';

const [origin, accountPath, photoPath, playwrightModule, outPath, annotationsPath, mode] = process.argv.slice(2);
// --auto drives review through the PWA itself: one correction, coverage attestation and confirmation, or the
// duplicate decision when the same photo was already uploaded.
const auto = annotationsPath === '--auto' || mode === '--auto';
const interactive = annotationsPath === '--interactive' || mode === '--interactive' || mode === '--resume';
const resume = mode === '--resume';
if (mode !== undefined && !['--interactive', '--resume', '--auto'].includes(mode)) throw new Error('Expected --interactive, --resume or --auto.');
if (interactive && !process.stdin.isTTY) throw new Error('Interactive review requires a terminal.');
const existingReceiptId = resume ? JSON.parse(await readFile(outPath, 'utf8')).receiptId : null;
if (resume && !/^[0-9a-f-]{36}$/i.test(existingReceiptId ?? '')) throw new Error('No review receipt in the private result file.');
const annotations = annotationsPath && !annotationsPath.startsWith('--')
  ? JSON.parse(await readFile(annotationsPath, 'utf8')).lines
  : null;
const { chromium } = await import(pathToFileURL(playwrightModule));
const account = JSON.parse(await readFile(accountPath, 'utf8'));
const extension = resume ? null : extname(photoPath).toLowerCase();
const mimeType = { '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.png': 'image/png', '.webp': 'image/webp' }[extension];
if (!resume && !mimeType) throw new Error('Expected a JPEG, PNG or WebP fixture.');
const photo = resume ? null : { name: 'receipt' + extension, mimeType, buffer: await readFile(photoPath) };
const mobile = process.env.BBASKET_SMOKE_MOBILE === 'true';
const browser = await chromium.launch({ channel: 'chrome', headless: !interactive, args: process.env.SPKI ? ['--ignore-certificate-errors-spki-list=' + process.env.SPKI] : [] });
const result = { steps: [], mobile };
const step = (name, ok, extra = {}) => {
  result.steps.push({ name, ok, ...extra });
  console.log((ok ? 'PASS ' : 'FAIL ') + name, JSON.stringify(extra));
  if (!ok) process.exitCode = 1;
};
let pageErrors = 0;
let stage = 'login';

function boxMetrics(expected, actual) {
  const normalize = text => text.trim().replace(/\s+/gu, ' ');
  const valid = box => box && [box.x, box.y, box.width, box.height].every(Number.isFinite)
    && box.x >= 0 && box.y >= 0 && box.width > 0 && box.height > 0
    && box.x + box.width <= 1 + Number.EPSILON && box.y + box.height <= 1 + Number.EPSILON;
  const iou = (a, b) => {
    const width = Math.max(0, Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x));
    const height = Math.max(0, Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y));
    const area = width * height;
    return area / (a.width * a.height + b.width * b.height - area);
  };
  const references = expected.map(line => normalize(line.text));
  const predictions = actual.map(line => normalize(line.text));
  const overlaps = expected.map(reference => actual.map(fragment => valid(fragment.box) ? iou(reference.bbox, fragment.box) : 0));
  const count = (threshold, requireText) => {
    const assigned = new Map();
    const assign = (reference, visited) => {
      for (let fragment = 0; fragment < actual.length; fragment++) {
        if (visited.has(fragment) || overlaps[reference][fragment] < threshold
          || (requireText && references[reference] !== predictions[fragment])) continue;
        visited.add(fragment);
        const previous = assigned.get(fragment);
        if (previous !== undefined && !assign(previous, visited)) continue;
        assigned.set(fragment, reference);
        return true;
      }
      return false;
    };
    for (let reference = 0; reference < expected.length; reference++) assign(reference, new Set());
    return assigned.size;
  };
  return {
    expected: expected.length,
    fragments: actual.length,
    validBoxes: actual.filter(fragment => valid(fragment.box)).length,
    textAndBox50: count(0.5, true),
    textAndBox75: count(0.75, true),
    geometry50: count(0.5, false),
    geometry75: count(0.75, false),
  };
}
try {
  const ctx = await browser.newContext(mobile
    ? { viewport: { width: 360, height: 780 }, isMobile: true, hasTouch: true }
    : { viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  page.setDefaultTimeout(30_000);
  page.on('pageerror', () => pageErrors++);
  await page.goto(origin);
  assert.equal(await page.evaluate(() => window.isSecureContext), true);
  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password').fill(account.password);
  await page.getByRole('button', { name: 'Accedi', exact: true }).click();
  await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
  step('login', true);

  const processing = page.getByRole('heading', { name: 'Estrazione in corso' });
  const quad = page.getByRole('heading', { name: 'Quadratura', exact: true });
  if (resume) {
    stage = 'resume review';
    await page.goto(`${origin}/?scontrino=${existingReceiptId}`);
    await quad.waitFor();
    step('resumed draft review', true);
  } else {
    stage = 'upload and extraction';
    await page.getByRole('button', { name: 'Acquisisci foto' }).click();
    await page.locator('input[type="file"][multiple]').setInputFiles(photo);
    await page.locator('.capture-grid img').first().waitFor();
    const completed = page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/complete') && r.request().method() === 'POST', { timeout: 120_000 });
    const t0 = Date.now();
    await page.getByRole('button', { name: 'Carica ed estrai' }).click();
    const resp = await completed;
    step('upload+complete', resp.status() === 202, { status: resp.status(), uploadMs: Date.now() - t0 });
    if (resp.status() !== 202) throw new Error('Upload did not complete.');
    const tComplete = Date.now();
    await processing.or(quad).first().waitFor({ timeout: 60_000 });
    await quad.waitFor({ timeout: 11 * 60_000 });
    result.extractionWallMs = Date.now() - tComplete;
    step('live extraction reached review', true, { wallSeconds: Math.round(result.extractionWallMs / 1000) });
  }

  stage = 'review';
  const receiptId = new URL(page.url()).searchParams.get('scontrino');
  assert.ok(receiptId);
  result.receiptId = receiptId;
  const data = await page.evaluate(async ({ id, measure }) => {
    const get = async path => {
      const response = await fetch(path, { cache: 'no-store' });
      if (!response.ok) throw new Error('Could not read review data.');
      return response.json();
    };
    const receipt = await get(`/api/v1/receipts/${id}`);
    const base = `/api/v1/receipts/${id}/drafts/${receipt.workingDraftId}`;
    const draft = await get(base);
    const extraction = await get(base + '/extraction');
    const strip = (extraction.review?.evidence ?? []);
    const sources = extraction.review?.lineSources ?? [];
    const withBox = new Set(strip.filter(e => e.originalBox).map(e => e.fragmentId));
    const predictions = measure ? (extraction.fragments ?? []).filter(f => f.pageIndex === 0).map(f => ({
      text: f.rawText,
      box: strip.find(e => e.fragmentId === f.id && e.readStatus === 'Exact' && e.originalBox)?.originalBox ?? null,
    })) : undefined;
    const lines = draft.lines.map(l => {
      const src = sources.find(s => s.lineIdentityId === l.lineIdentityId);
      return { fragments: src?.fragmentIds?.length ?? 0, boxed: (src?.fragmentIds ?? []).some(f => withBox.has(f)), hasAmount: l.lineAmount != null };
    });
    return { status: draft.status, lineCount: draft.lines.length, fragments: extraction.fragments?.length ?? 0,
      evidence: strip.length, evidenceWithBox: strip.filter(e => e.originalBox).length, lines,
      warningCount: extraction.review?.warnings?.length ?? 0, warnings: extraction.review?.warnings ?? [],
      duplicatePending: !!draft.duplicate?.pending,
      coverageComplete: extraction.coverageComplete === true,
      headerFilled: { merchant: !!draft.header.merchantName, date: !!draft.header.purchaseDate, total: !!draft.header.declaredTotal, currency: !!draft.header.currency, number: !!draft.header.receiptNumber },
      imageCount: draft.images?.length ?? 0, predictions };
  }, { id: receiptId, measure: Boolean(annotations) });
  const { lines, predictions, ...counts } = data;
  result.api = { ...counts, linesBoxed: lines.filter(l => l.boxed).length, linesWithFragments: lines.filter(l => l.fragments > 0).length, linesWithAmount: lines.filter(l => l.hasAmount).length };
  console.log('API-AGG', JSON.stringify(result.api));
  if (annotations) {
    result.boxes = boxMetrics(annotations, predictions);
    console.log('BOX-AGG', JSON.stringify(result.boxes));
  }

  // Quadratura as shown by the UI.
  const tag = (await page.locator('.review-quadrature .badge').innerText()).trim();
  result.ui = { quadraturaTag: tag, issueCount: await page.locator('.review-anomalies li').count() };
  console.log('UI-QUAD', JSON.stringify(result.ui));

  // Row-by-row selection check on the photo (lines live in the "Articoli" tab of the review).
  await page.getByRole('tab', { name: 'Articoli' }).click();
  const otherRows = page.locator('details > summary:has-text("Altre voci")');
  if (await otherRows.count()) await otherRows.click();
  const articles = page.locator('article.editable-line');
  const n = await articles.count();
  let withMarks = 0;
  for (let i = 0; i < n; i++) {
    await articles.nth(i).locator('summary').click();
    await page.waitForTimeout(150);
    const marks = await page.locator('.image-mark.selected-mark').count();
    if (marks > 0) withMarks++;
  }
  result.ui.rowsInUi = n; result.ui.rowsWithSelectedMarks = withMarks;
  result.ui.totalMarks = await page.locator('.image-mark').count();
  step('review row selection highlights', withMarks > 0, { rowsInUi: n, rowsWithSelectedMarks: withMarks, totalMarks: result.ui.totalMarks });
  const normalConfirm = page.getByRole('button', { name: 'Conferma scontrino', exact: true });
  const approval = page.getByLabel('Ho verificato tutte le pagine e le voci.');
  result.ui.normalConfirmEnabled = (await normalConfirm.count()) > 0 && await normalConfirm.isEnabled();
  result.ui.attestationAvailable = (await approval.count()) > 0;
  console.log('CONFIRM-AVAILABILITY', JSON.stringify({
    normalConfirmEnabled: result.ui.normalConfirmEnabled, attestationAvailable: result.ui.attestationAvailable,
  }));

  stage = 'confirm and history';
  const confirmStatuses = [];
  page.on('response', r => {
    if (new URL(r.url()).pathname.endsWith('/confirm') && r.request().method() === 'POST') confirmStatuses.push(r.status());
  });
  if (auto && result.api.duplicatePending) {
    stage = 'duplicate decision';
    await page.getByRole('tab', { name: /^Anomalie/ }).click(); // the duplicate panel lives in the anomalies tab
    const panel = page.locator('section[aria-labelledby="duplicate-title"]');
    // Second select of the panel: the first chooses the matching receipt.
    await panel.locator('select').nth(1).selectOption('DiscardDuplicate');
    await panel.getByLabel('Motivo della decisione').fill('Stessa foto caricata due volte (verifica T18).');
    const decided = page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/duplicate-decision') && r.request().method() === 'POST');
    await panel.getByRole('button', { name: 'Salva decisione' }).click();
    const decision = await decided;
    const after = await page.evaluate(async id => (await (await fetch(`/api/v1/receipts/${id}`, { cache: 'no-store' })).json()).status, receiptId);
    step('duplicate detected and discarded', decision.ok(), { decisionStatus: decision.status(), status: after });
  } else if (auto) {
    stage = 'correction';
    const first = page.locator('article.editable-line').first();
    await first.locator('summary').click();
    const description = first.getByLabel('Descrizione');
    await description.fill(((await description.inputValue()) || 'Voce') + ' (rivista)');
    await page.getByRole('button', { name: 'Salva bozza' }).click();
    await page.getByText('Bozza salvata.').waitFor();
    step('correction saved in PWA', true);
    stage = 'confirm';
    // An edited draft no longer has extracted coverage: the reviewer attests it before confirming.
    if (!(await normalConfirm.isEnabled()) && await approval.count()) await approval.check();
    let enabled = false;
    for (let attempt = 0; attempt < 20 && !enabled; attempt++) {
      enabled = await normalConfirm.isEnabled();
      if (!enabled) await page.waitForTimeout(250);
    }
    const tagAfterEdit = (await page.locator('.review-quadrature .badge').innerText()).trim();
    step('normal confirmation available after review', enabled, { quadraturaTag: tagAfterEdit,
      issues: await page.locator('.review-anomalies li').count() });
    if (!enabled) throw new Error('Normal confirmation unavailable after review.');
    await normalConfirm.click();
    await page.getByRole('heading', { name: /^Revisione 1$/ }).waitFor();
    step('confirm', confirmStatuses.includes(201), { statuses: confirmStatuses });
    const published = await page.evaluate(async id => {
      const r = await (await fetch(`/api/v1/receipts/${id}`, { cache: 'no-store' })).json();
      const revision = await (await fetch(`/api/v1/receipts/${id}/revisions/${r.publishedRevisionId}`, { cache: 'no-store' })).json();
      return { hasPublished: !!r.publishedRevisionId, status: r.status, reconciliation: revision.reconciliationStatus,
        computedDue: revision.computedDue, declaredTotal: revision.header?.declaredTotal ?? null };
    }, receiptId);
    result.published = published;
    step('published revision exists', published.hasPublished, published);
    await page.getByRole('button', { name: 'Torna agli scontrini' }).click();
    await page.goto(origin + '/?vista=scontrini');
    await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
    const confirmed = page.locator('.receipt-table .badge', { hasText: 'Confermato' });
    await confirmed.first().waitFor({ timeout: 15_000 }).catch(() => {});
    const confirmedTags = await confirmed.count();
    step('personal history lists confirmed receipt', confirmedTags >= 1, { confirmedTags });
  } else if (!interactive) {
    result.confirmation = 'NOT RUN';
    console.log('NOT RUN confirm and history (interactive review required)');
    process.exitCode = 1;
  } else {
    const terminal = createInterface({ input: process.stdin, output: process.stdout });
    try {
      await terminal.question('Review and confirm in Chrome, then press Enter here (or press Enter to record an incomplete run). ');
    } finally {
      terminal.close();
    }
    step('confirm', confirmStatuses.includes(201), { statuses: confirmStatuses });
    if (!confirmStatuses.includes(201)) throw new Error('No successful confirmation.');
    await page.getByRole('heading', { name: /^Revisione 1$/ }).waitFor();
    const published = await page.evaluate(async id => {
      const r = await (await fetch(`/api/v1/receipts/${id}`, { cache: 'no-store' })).json();
      return { hasPublished: !!r.publishedRevisionId, hasWorkingDraft: !!r.workingDraftId, status: r.status };
    }, receiptId);
    step('published revision exists', published.hasPublished, published);
    const tagPub = (await page.locator('#published-title').locator('xpath=..').locator('.receipt-tag').innerText()).trim();
    result.publishedTag = tagPub;
    // History personal list via UI.
    await page.getByRole('button', { name: 'Torna agli scontrini' }).click();
    await page.goto(origin + '/?vista=scontrini');
    await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
    const listed = await page.locator('.receipt-table tbody tr').count();
    const confirmedTags = await page.locator('.receipt-table .badge', { hasText: 'Confermato' }).count();
    step('personal history lists confirmed receipt', listed >= 1 && confirmedTags >= 1, { listed, confirmedTags });
  }
  step('no uncaught browser errors', pageErrors === 0, { count: pageErrors });
} catch (error) {
  // First line only: Playwright reports the failed locator, never page content.
  step('script', false, { stage, timedOut: error instanceof Error && error.name === 'TimeoutError',
    error: String(error instanceof Error ? error.message : error).split('\n')[0].slice(0, 200) });
} finally {
  await writeFile(outPath, JSON.stringify(result, null, 1));
  await browser.close();
}
