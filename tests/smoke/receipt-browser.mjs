import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const [origin, accountAPath, accountBPath, playwrightModule] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(playwrightModule));
const [owner, other] = await Promise.all([accountAPath, accountBPath].map(async path => JSON.parse(await readFile(path, 'utf8'))));
const chromePath = process.env.BBASKET_SMOKE_CHROME_PATH;
const chromeSpki = process.env.BBASKET_SMOKE_CHROME_SPKI;
if (chromeSpki && (!/^[A-Za-z0-9+/]{43}=$/.test(chromeSpki)
  || Buffer.from(chromeSpki, 'base64').toString('base64') !== chromeSpki)) {
  throw new Error('BBASKET_SMOKE_CHROME_SPKI must be one base64 SHA-256 SPKI pin.');
}
const browser = await chromium.launch({
  ...(chromePath ? { executablePath: chromePath } : { channel: process.env.BBASKET_SMOKE_CHROME_CHANNEL ?? 'chromium' }),
  ...(chromeSpki ? { args: [`--ignore-certificate-errors-spki-list=${chromeSpki}`] } : {}),
});
const errors = [];

async function signIn(page, account) {
  page.setDefaultTimeout(20_000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin);
  assert.equal(await page.evaluate(() => window.isSecureContext), true, 'trusted HTTPS browser context');
  await page.getByLabel('Email').fill(account.email);
  await page.getByLabel('Password').fill(account.password);
  await page.getByRole('button', { name: 'Accedi', exact: true }).click();
  await page.getByRole('heading', { name: 'I miei scontrini' }).waitFor();
}

function response(page, status, path, method = 'GET') {
  return page.waitForResponse(item => new URL(item.url()).pathname.endsWith(path)
    && item.request().method() === method && item.status() === status);
}

async function editHeader(page, merchant, total) {
  await page.getByRole('tab', { name: 'Dati scontrino', exact: true }).click();
  await page.getByLabel('Esercente', { exact: true }).fill(merchant);
  await page.getByLabel('Data', { exact: true }).fill('2026-11-30');
  await page.getByLabel('Totale stampato', { exact: true }).fill(total);
  await page.getByLabel('Valuta', { exact: true }).fill('EUR');
}

async function addLine(page, description, amount) {
  await page.getByRole('tab', { name: 'Articoli', exact: true }).click();
  await page.getByRole('button', { name: 'Aggiungi riga' }).click();
  await page.getByLabel('Descrizione', { exact: true }).fill(description);
  await page.getByLabel('Importo della riga', { exact: true }).fill(amount);
}

async function save(page) {
  const saved = response(page, 200, '/review');
  await page.getByRole('button', { name: 'Salva bozza', exact: true }).click();
  assert.equal((await saved).headers()['cache-control'], 'private, no-store');
  await page.getByText('Bozza salvata.', { exact: true }).waitFor();
}

async function confirm(page, name, revision) {
  const published = response(page, 201, '/confirm', 'POST');
  await page.getByRole('button', { name, exact: true }).click();
  const requestHeaders = (await published).request().headers();
  assert.match(requestHeaders['if-match'] ?? '', /^"[1-9]\d*"$/);
  assert.ok(requestHeaders['idempotency-key']);
  await page.getByRole('heading', { name: `Revisione ${revision}`, exact: true }).waitFor();
}

async function syntheticPage(page, index) {
  const encoded = await page.evaluate(number => {
    const image = document.createElement('canvas');
    image.width = 220;
    image.height = 240;
    const ink = image.getContext('2d');
    ink.fillStyle = 'white';
    ink.fillRect(0, 0, image.width, image.height);
    ink.fillStyle = 'black';
    ink.font = '16px monospace';
    ink.fillText(`PAGINA SINTETICA ${number}`, 15, 30);
    return image.toDataURL('image/png').split(',')[1];
  }, index);
  return { name: `synthetic-${index}.png`, mimeType: 'image/png', buffer: Buffer.from(encoded, 'base64') };
}

async function verifyEvidence(browser, mobile, capture) {
  const fixture = await capture.evaluate(async () => {
    const receiptId = new URL(location.href).searchParams.get('scontrino');
    const receiptPath = `/api/v1/receipts/${receiptId}`;
    const receipt = await (await fetch(receiptPath, { cache: 'no-store' })).json();
    const draftPath = `${receiptPath}/drafts/${receipt.workingDraftId}`;
    const [draft, extraction] = await Promise.all([draftPath, draftPath + '/extraction']
      .map(async path => (await fetch(path, { cache: 'no-store' })).json()));
    return { line: draft.lines[0], extraction };
  });
  const desktop = await browser.newContext({ viewport: { width: 1280, height: 900 },
    serviceWorkers: 'block', storageState: await mobile.storageState() });
  try {
    const page = await desktop.newPage();
    page.setDefaultTimeout(20_000);
    // The built-in fake supplies incomplete coverage. Exercise presentation with additional synthetic evidence.
    const { line, extraction } = fixture;
    const fragments = ['Frammento sintetico uno', 'Frammento sintetico due', 'Frammento senza riquadro'].map((rawText, index) => ({
      id: randomUUID(), rawText, sequence: index, pageIndex: 0, segmentIndex: 0, kind: 'Product',
    }));
    extraction.fragments = fragments;
    extraction.review.lineSources = [{ lineIdentityId: line.lineIdentityId, lineVersionId: line.lineVersionId,
      fragmentIds: fragments.map(fragment => fragment.id) }];
    extraction.review.evidence = fragments.slice(0, 2).map((fragment, index) => ({
      fieldPath: 'rawText', fragmentId: fragment.id, pageIndex: 0, segmentIndex: 0, printedText: fragment.rawText,
      originalBox: { x: .08, y: .12 + index * .17, width: .55, height: .09 }, readStatus: index === 0 ? 'Exact' : 'Partial',
    }));
    await page.route('**/extraction', route => route.fulfill({ json: extraction, headers: { 'cache-control': 'private, no-store' } }));
    await page.goto(capture.url());
    const preview = page.getByRole('img', { name: 'Originale pagina 1' });
    await preview.waitFor();
    const initial = await page.locator('receipt-evidence').boundingBox();
    const ratio = page.getByRole('slider', { name: 'Larghezza del pannello originale' });
    await ratio.focus();
    await ratio.press('End');
    const resized = await page.locator('receipt-evidence').boundingBox();
    assert.ok(resized.width > initial.width, 'resizable desktop split');
    await page.getByRole('button', { name: 'Frammento sintetico uno (posizione stimata)' }).click();
    await page.getByText('Frammento senza riquadro', { exact: true }).waitFor();
    assert.equal(await page.locator('.image-mark.selected-mark').count(), 2);
    assert.equal(await page.locator('.image-mark[aria-label*="senza riquadro"]').count(), 0);
    assert.equal(await page.locator('.editable-line.active-line').count(), 1);
    assert.equal(await page.getByText('170%', { exact: true }).count(), 1);
    await page.getByLabel('Descrizione', { exact: true }).fill('Controllo della selezione');
    assert.equal(await page.locator('.image-mark.selected-mark').count(), 2, 'sync while editing');
    console.log('PASS Chrome desktop: pannelli ridimensionabili, zoom, selezione foto-riga, due frammenti e fallback senza riquadro.');
  } finally {
    await desktop.close();
  }
}

try {
  const desktop = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const mobile = await browser.newContext({ viewport: { width: 360, height: 780 }, isMobile: true, hasTouch: true });
  const manual = await desktop.newPage();
  const capture = await mobile.newPage();
  await Promise.all([signIn(manual, owner), signIn(capture, other)]);

  await manual.getByRole('button', { name: 'Inserisci a mano' }).click();
  await editHeader(manual, 'Mercato sintetico', '3,50');
  const receiptNumber = randomUUID();
  await manual.getByText('Altri dati stampati', { exact: true }).click();
  await manual.getByLabel('Numero scontrino', { exact: true }).fill(receiptNumber);
  await manual.getByLabel('Indirizzo', { exact: true }).fill('Via sintetica 1');
  await addLine(manual, 'Voce manuale sintetica', '3,50');
  await save(manual);
  await confirm(manual, 'Conferma scontrino', 1);
  const manualId = new URL(manual.url()).searchParams.get('scontrino');
  assert.ok(manualId);
  const duplicateId = await manual.evaluate(async ({ key, receiptNumber }) => {
    const { requestToken } = await (await fetch('/api/v1/auth/csrf', { cache: 'no-store' })).json();
    const response = await fetch('/api/v1/receipts', { method: 'POST', cache: 'no-store', headers: {
      'Content-Type': 'application/json', 'Idempotency-Key': key, 'X-CSRF-TOKEN': requestToken,
    }, body: JSON.stringify({ header: { merchantName: 'Mercato sintetico', merchantAddress: 'Via sintetica 1',
      receiptNumber, purchaseDate: '2026-11-30', currency: 'EUR', declaredTotal: '3.50' },
    lines: [{ description: 'Duplicato sintetico', kind: 'Product', lineAmount: '3.50' }] }) });
    if (response.status !== 201) throw new Error('Setup duplicato non riuscito.');
    return (await response.json()).receiptId;
  }, { key: randomUUID(), receiptNumber });
  await manual.goto(`${origin}/?scontrino=${duplicateId}`);
  await manual.getByRole('tab', { name: 'Anomalie', exact: true }).click();
  await manual.getByRole('heading', { name: 'Possibile duplicato', exact: true }).waitFor();
  assert.equal(await manual.getByRole('button', { name: 'Conferma scontrino', exact: true }).isDisabled(), true);
  await manual.getByLabel('Motivo della decisione', { exact: true }).fill('Due acquisizioni sintetiche distinte');
  await manual.getByRole('button', { name: 'Salva decisione', exact: true }).click();
  await manual.getByText('Scelta sul duplicato salvata.').waitFor();
  await manual.goto(`${origin}/?scontrino=${manualId}`);
  await manual.getByRole('button', { name: 'Crea rettifica' }).click();
  await manual.getByLabel('Motivo', { exact: true }).fill('Prova sintetica di rettifica');
  await manual.getByRole('button', { name: 'Esegui operazione' }).click();
  await manual.getByRole('tab', { name: 'Dati scontrino', exact: true }).click();
  await manual.getByLabel('Totale stampato', { exact: true }).fill('4,00');
  await save(manual);
  await manual.getByLabel('Motivo della conferma con scostamento').fill('Scostamento sintetico verificato');
  await confirm(manual, 'Conferma con scostamento', 2);
  await manual.getByRole('button', { name: 'Storico', exact: true }).click();
  await manual.getByRole('button', { name: /^Revisione 1/ }).click();
  await manual.getByRole('heading', { name: 'Revisione 1', exact: true }).waitFor();
  assert.equal(await manual.getByText('Voce manuale sintetica', { exact: true }).count(), 1);
  await manual.getByRole('button', { name: 'Annulla scontrino', exact: true }).click();
  await manual.getByLabel('Motivo', { exact: true }).fill('Annullamento sintetico');
  await manual.getByRole('button', { name: 'Esegui operazione' }).click();
  await manual.getByText('Scontrino annullato. Lo storico è disponibile.').waitFor();
  console.log('PASS Chrome desktop: manuale senza foto, duplicato, conferma, rettifica con permesso di scostamento, storico e annullamento.');

  const foreign = await capture.evaluate(async id => (await fetch(`/api/v1/receipts/${id}`, { cache: 'no-store' })).status, manualId);
  assert.equal(foreign, 404, 'other workspace isolation');
  const restricted = await capture.evaluate(async () => (await fetch('/api/v1/admin/ai/specialists', { cache: 'no-store' })).status);
  assert.equal(restricted, 403, 'operator without permission for AI admin');
  await capture.getByRole('button', { name: 'Account', exact: true }).click();
  const accountDialog = capture.getByRole('dialog', { name: 'Account', exact: true });
  await accountDialog.getByLabel('Tema', { exact: true }).selectOption('dark');
  await accountDialog.getByRole('button', { name: 'Chiudi account', exact: true }).click();
  await accountDialog.waitFor({ state: 'hidden' });
  await capture.getByRole('button', { name: 'Acquisisci foto' }).click();
  assert.equal(await capture.locator('input[capture]').getAttribute('capture'), 'environment');
  const first = await syntheticPage(capture, 1);
  const second = await syntheticPage(capture, 2);
  await capture.locator('input[type="file"][multiple]').setInputFiles([first, second]);
  const previews = capture.locator('.capture-grid img');
  await previews.nth(1).waitFor();
  const secondUrl = await previews.nth(1).getAttribute('src');
  await capture.getByRole('button', { name: 'Sposta pagina 2 prima' }).click();
  await capture.waitForFunction(expected => document.querySelector('.capture-grid img')?.getAttribute('src') === expected, secondUrl);
  const completed = response(capture, 202, '/complete', 'POST');
  await capture.getByRole('button', { name: 'Carica ed estrai' }).click();
  const { jobId } = await (await completed).json();
  assert.ok(jobId);
  await capture.getByRole('heading', { name: 'Quadratura', exact: true }).waitFor();
  await capture.getByRole('tab', { name: 'Anomalie', exact: true }).click();
  await capture.getByText('Copertura delle voci da verificare.').waitFor();
  await capture.getByRole('button', { name: 'Apri foto originale', exact: true }).click();
  const original = capture.getByRole('img', { name: 'Originale pagina 1' });
  await original.waitFor();
  assert.equal(await original.evaluate(async node => {
    const bytes = await (await fetch(node.src)).arrayBuffer();
    return Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes)), byte => byte.toString(16).padStart(2, '0')).join('');
  }), createHash('sha256').update(second.buffer).digest('hex'));
  await capture.getByRole('button', { name: 'Ingrandisci immagine' }).click();
  await capture.getByText('125%', { exact: true }).waitFor();
  assert.equal(await capture.locator('ion-content').evaluate(async el => {
    const scroll = await el.getScrollElement();
    return scroll.scrollWidth <= scroll.clientWidth;
  }), true, '360px mobile horizontal fit');
  await capture.getByRole('button', { name: 'Chiudi foto originale', exact: true }).click();

  await capture.getByRole('button', { name: 'Rielabora immagini' }).click();
  await capture.getByLabel('Motivo', { exact: true }).fill('Riprova sintetica');
  await capture.getByRole('button', { name: 'Esegui operazione' }).click();
  await capture.getByText('Confronta con la bozza precedente', { exact: true }).waitFor();
  await editHeader(capture, 'Mercato foto sintetico', '2,25');
  await addLine(capture, 'Voce foto sintetica', '2,25');
  await save(capture);
  await verifyEvidence(browser, mobile, capture);
  assert.equal(await capture.getByRole('button', { name: 'Conferma scontrino', exact: true }).isDisabled(), true);
  await capture.getByLabel('Ho verificato tutte le pagine e le voci.').check();
  await confirm(capture, 'Conferma scontrino', 1);
  assert.equal(await capture.evaluate(async () => {
    await Promise.race([navigator.serviceWorker.ready, new Promise((_, reject) => setTimeout(reject, 20_000, new Error('Service worker non pronto.')))]);
    const names = await caches.keys();
    if (names.length === 0) return false;
    for (const name of names) {
      const entries = await (await caches.open(name)).keys();
      if (entries.some(request => request.url.includes('/api/') || request.url.startsWith('blob:'))) return false;
    }
    return true;
  }), true, 'only public shell cached');
  const captureDetailUrl = capture.url();
  const mobileReceiptsLink = capture.getByRole('navigation', { name: 'Navigazione mobile' })
    .getByRole('link', { name: 'Scontrini', exact: true });
  assert.equal(await mobileReceiptsLink.getAttribute('aria-current'), 'page', 'mobile receipts destination active on detail');
  await mobileReceiptsLink.click();
  assert.equal(await mobileReceiptsLink.getAttribute('aria-current'), 'page', 'mobile receipts destination active on list');
  await capture.getByRole('heading', { name: 'I miei scontrini', exact: true }).waitFor();
  await capture.goto(captureDetailUrl);
  await capture.getByRole('button', { name: 'Apri foto originale', exact: true }).click();
  const publishedImage = capture.getByRole('img', { name: 'Originale pagina 1' });
  await publishedImage.waitFor();
  const publishedPreview = await publishedImage.getAttribute('src');
  await capture.getByRole('button', { name: 'Chiudi foto originale', exact: true }).click();
  await mobile.clearCookies({ name: '__Host-bbasket' });
  const unauthorized = response(capture, 401, '/receipts');
  await mobileReceiptsLink.click();
  await unauthorized;
  await capture.getByRole('heading', { name: 'Accedi', exact: true }).waitFor();
  assert.equal(await capture.locator('receipt-evidence').count(), 0);
  assert.equal(await capture.evaluate(async url => {
    try { await fetch(url); return false; }
    catch { return true; }
  }, publishedPreview), true, 'private object URL revoked');
  const desktopReceiptsLink = manual.getByRole('navigation', { name: 'Navigazione principale' })
    .getByRole('link', { name: 'Scontrini', exact: true });
  assert.equal(await desktopReceiptsLink.getAttribute('aria-current'), 'page', 'desktop receipts destination active on detail');
  await desktopReceiptsLink.click();
  assert.equal(await desktopReceiptsLink.getAttribute('aria-current'), 'page', 'desktop receipts destination active on list');
  await manual.getByRole('heading', { name: 'I miei scontrini', exact: true }).waitFor();
  await manual.getByRole('button', { name: 'Account', exact: true }).click();
  await manual.getByRole('dialog', { name: 'Account', exact: true })
    .getByRole('button', { name: 'Esci', exact: true }).click();
  await manual.getByRole('heading', { name: 'Accedi', exact: true }).waitFor();
  assert.deepEqual(errors, [], 'uncaught browser errors');
  console.log(`PASS Chrome ${browser.version()} desktop+360px: acquisizione multipagina riordinata, originale, fake Quartz, retry, copertura, A/B, nav, 403, 401 e cache.`);
} catch (error) {
  console.error(error instanceof Error ? error.message.split('\n', 1)[0] : 'Smoke browser non riuscito.');
  process.exitCode = 1;
} finally {
  await browser.close();
}
