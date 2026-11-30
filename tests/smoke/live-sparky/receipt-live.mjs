import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const [origin, accountPath, photoPath, playwrightModule, outPath] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(playwrightModule));
const account = JSON.parse(await readFile(accountPath, 'utf8'));
const photo = await readFile(photoPath);
const browser = await chromium.launch({ channel: 'chrome', args: process.env.SPKI ? ['--ignore-certificate-errors-spki-list=' + process.env.SPKI] : [] });
const result = { steps: [] };
const step = (name, ok, extra = {}) => { result.steps.push({ name, ok, ...extra }); console.log((ok ? 'PASS ' : 'FAIL ') + name, JSON.stringify(extra)); };
const errors = [];
try {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await ctx.newPage();
  page.setDefaultTimeout(30_000);
  page.on('pageerror', e => errors.push(e.message));
  await page.goto(origin);
  assert.equal(await page.evaluate(() => window.isSecureContext), true);
  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password').fill(account.password);
  await page.getByRole('button', { name: 'Accedi', exact: true }).click();
  await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
  step('login', true);

  await page.getByRole('button', { name: 'Acquisisci foto' }).click();
  await page.locator('input[type="file"][multiple]').setInputFiles({ name: 'receipt.jpeg', mimeType: 'image/jpeg', buffer: photo });
  await page.locator('.capture-grid img').first().waitFor();
  const completed = page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/complete') && r.request().method() === 'POST', { timeout: 120_000 });
  const t0 = Date.now();
  await page.getByRole('button', { name: 'Carica ed estrai' }).click();
  const resp = await completed;
  step('upload+complete', resp.status() === 202, { status: resp.status(), uploadMs: Date.now() - t0 });
  const tComplete = Date.now();
  const processing = page.getByRole('heading', { name: 'Estrazione in corso' });
  const quad = page.getByRole('heading', { name: 'Quadratura', exact: true });
  await processing.or(quad).first().waitFor({ timeout: 60_000 });
  await quad.waitFor({ timeout: 11 * 60_000 });
  result.extractionWallMs = Date.now() - tComplete;
  step('live extraction reached review', true, { wallSeconds: Math.round(result.extractionWallMs / 1000) });

  const receiptId = new URL(page.url()).searchParams.get('scontrino');
  const data = await page.evaluate(async id => {
    const get = async p => (await fetch(p, { cache: 'no-store' })).json();
    const receipt = await get(`/api/v1/receipts/${id}`);
    const base = `/api/v1/receipts/${id}/drafts/${receipt.workingDraftId}`;
    const draft = await get(base);
    const extraction = await get(base + '/extraction');
    const strip = (extraction.review?.evidence ?? []);
    const sources = extraction.review?.lineSources ?? [];
    const withBox = new Set(strip.filter(e => e.originalBox).map(e => e.fragmentId));
    const lines = draft.lines.map(l => {
      const src = sources.find(s => s.lineIdentityId === l.lineIdentityId);
      return { id: l.lineIdentityId, fragments: src?.fragmentIds?.length ?? 0, boxed: (src?.fragmentIds ?? []).some(f => withBox.has(f)), hasAmount: l.lineAmount != null, kind: l.kind };
    });
    return { status: draft.status, lineCount: draft.lines.length, fragments: extraction.fragments?.length ?? 0,
      evidence: strip.length, evidenceWithBox: strip.filter(e => e.originalBox).length, lines,
      warnings: extraction.review?.warnings ?? [], review: extraction.review ? { status: extraction.review.status ?? null } : null,
      headerFilled: { merchant: !!draft.header.merchantName, date: !!draft.header.purchaseDate, total: !!draft.header.declaredTotal, currency: draft.header.currency ?? null, number: !!draft.header.receiptNumber },
      imageCount: draft.images?.length ?? 0 };
  }, receiptId);
  result.api = { ...data, lines: undefined, linesBoxed: data.lines.filter(l => l.boxed).length, linesWithFragments: data.lines.filter(l => l.fragments > 0).length };
  console.log('API-AGG', JSON.stringify(result.api));

  // Quadratura as shown by the UI.
  const tag = (await page.locator('.totals .receipt-tag').innerText()).trim();
  const issues = await page.locator('.issues li').allInnerTexts();
  result.ui = { quadraturaTag: tag, issueLabels: issues.map(t => t.split('\n')[0].trim()) };
  console.log('UI-QUAD', JSON.stringify(result.ui));

  // Row-by-row selection check on the photo.
  await page.locator('details > summary:has-text("Altre voci")').click().catch(() => {});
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
  step('review row selection highlights', n > 0, { rowsInUi: n, rowsWithSelectedMarks: withMarks, totalMarks: result.ui.totalMarks });
  await page.screenshot({ path: outPath.replace('.json', '-review.png'), fullPage: false });

  // Confirm.
  const normal = page.getByRole('button', { name: 'Conferma scontrino', exact: true });
  const disc = page.getByRole('button', { name: 'Conferma con scostamento', exact: true });
  const att = page.getByLabel('Ho verificato tutte le pagine e le voci.');
  let mode = 'none';
  if (await att.count()) { await att.check(); result.attestationUsed = true; }
  await page.waitForTimeout(300);
  if (await normal.count() && await normal.isEnabled()) mode = 'Normal';
  else if (await disc.count()) {
    await page.getByLabel('Motivo della conferma con scostamento').fill('Prova live T18: scostamento verificato a vista');
    result.discrepancyUsed = true;
    mode = 'Discrepancy';
  }
  result.confirmMode = mode;
  if (mode === 'none') { step('confirm', false, { reason: 'no enabled confirm control', normalCount: await normal.count(), discCount: await disc.count() }); }
  else {
    const pub = page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/confirm') && r.request().method() === 'POST', { timeout: 60_000 });
    await (mode === 'Normal' ? normal : disc).click();
    const r = await pub;
    step('confirm', r.status() === 201, { mode, status: r.status(), attestation: !!result.attestationUsed });
    await page.getByRole('heading', { name: /^Revisione 1$/ }).waitFor();
    const published = await page.evaluate(async id => {
      const r = await (await fetch(`/api/v1/receipts/${id}`, { cache: 'no-store' })).json();
      return { hasPublished: !!r.publishedRevisionId, hasWorkingDraft: !!r.workingDraftId, status: r.status };
    }, receiptId);
    step('published revision exists', published.hasPublished, published);
    const tagPub = (await page.locator('#published-title').locator('xpath=..').locator('.receipt-tag').innerText()).trim();
    result.publishedTag = tagPub;
    // History personal list via UI.
    await page.getByRole('button', { name: '← Scontrini' }).click();
    await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
    const listed = await page.locator('.receipt-inbox .receipt-list li').count();
    const confirmedTags = await page.locator('.receipt-inbox .receipt-tag', { hasText: 'Confermato' }).count();
    step('personal history lists confirmed receipt', listed >= 1 && confirmedTags >= 1, { listed, confirmedTags });
    result.receiptId = receiptId;
  }
  assert.deepEqual(errors, []);
  step('no uncaught browser errors', true);
} catch (e) {
  step('script', false, { error: String(e.message).split('\n')[0] });
  try { const pg = browser.contexts()[0]?.pages()[0]; if (pg) await pg.screenshot({ path: outPath.replace('.json', '-fail.png') }); } catch {}
  process.exitCode = 1;
} finally {
  await writeFile(outPath, JSON.stringify(result, null, 1));
  await browser.close();
}
