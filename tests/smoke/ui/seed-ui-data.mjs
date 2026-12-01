import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, rename, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { api, createUiClient, launchChrome, loadAccount, loadStack, readJson, writeJson } from './ui-stack-client.mjs';

const productName = 'Pomodori pelati Vetta';
const merchandiseName = 'Pomodori pelati';
const receiptLines = [
  { description: productName, quantity: '2', unitPrice: '1.89', lineAmount: '3.78' },
  { description: 'Pasta di semola', quantity: '1', unitPrice: '1.29', lineAmount: '1.29' },
  { description: 'Olio extravergine', quantity: '1', unitPrice: '7.40', lineAmount: '7.40' },
];

function purchaseDate(date, offset = 0) {
  const day = new Date(`${date}T12:00:00Z`);
  day.setUTCDate(Math.max(1, day.getUTCDate() - offset));
  return day.toISOString().slice(0, 10);
}

async function syntheticImage(stack, playwrightModule, date) {
  const path = join(stack.dataDirectory, 'receipt-synthetic.png');
  try { return await readFile(path); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  const browser = await launchChrome(playwrightModule);
  try {
    const page = await browser.newPage({ viewport: { width: 440, height: 565 } });
    const [year, month, day] = date.split('-');
    await page.setContent(`<!doctype html><meta charset="utf-8"><style>
      body { margin: 0; background: #e8e4de; padding: 22px; color: #242424; font: 16px/1.5 monospace; }
      article { background: #fffdf5; padding: 26px; }
      header, footer { text-align: center; }
      h1 { font-size: 24px; margin: 0; }
      hr { border: 0; border-top: 1px dashed #555; margin: 19px 0; }
      dl { display: grid; grid-template-columns: 1fr auto; gap: 5px 17px; }
      dd { margin: 0; text-align: right; }
      strong { font-size: 18px; }
      </style><article><header><h1>MARKET ALFA</h1>Via del Mercato 12 · Città Esempio</header>
      <hr><p>${day}/${month}/${year} 09:42<br>DOCUMENTO DIMOSTRATIVO · UI-01</p><dl>
      <dt>PELATI VETTA 400 G ×2</dt><dd>3,78</dd><dt>PASTA DI SEMOLA</dt><dd>1,29</dd>
      <dt>OLIO EXTRAVERGINE</dt><dd>7,40</dd></dl><hr><dl><dt><strong>TOTALE EURO</strong></dt>
      <dd><strong>12,49</strong></dd><dt>CARTA</dt><dd>12,49</dd></dl><hr>
      <footer>GRAZIE E ARRIVEDERCI<br>SCONTRINO SINTETICO</footer></article>`);
    const image = await page.screenshot({ animations: 'disabled' });
    await writeFile(`${path}.pending`, image);
    await rename(`${path}.pending`, path);
    return image;
  } finally { await browser.close(); }
}

async function login(stack, name) {
  const client = createUiClient(stack);
  assert.ok(await client.signIn(await loadAccount(stack, name)), 'synthetic account cannot sign in');
  return client;
}

async function seed(stack, playwrightModule) {
  const progressPath = join(stack.dataDirectory, 'seed-progress.json');
  let state;
  try { state = await readJson(progressPath); }
  catch (error) {
    if (error.code !== 'ENOENT') throw error;
    const parts = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Rome', dateStyle: 'short' });
    state = { date: parts.format(new Date()), confirmed: {} };
    await writeJson(progressPath, state);
  }
  const save = () => writeJson(progressPath, state);
  const key = purpose => ({ 'Idempotency-Key': createHash('sha256').update(`${stack.project}/${purpose}`).digest('hex') });
  const { request } = await login(stack, 'a');
  const get = async path => (await request(api + path)).json();
  const post = async (path, json, headers = {}, expected = 201) =>
    (await request(api + path, { method: 'POST', json, headers, expected })).json();
  const findOrCreate = async (path, query, predicate, body) =>
    (await get(path + query)).find(predicate) ?? post(path, body);
  const search = name => `?q=${encodeURIComponent(name)}`;

  const category = await findOrCreate('/catalog/merchandise-categories', '', row => row.slug === 'dispensa-ui',
    { name: 'Dispensa sintetica', slug: 'dispensa-ui' });
  const merchandise = await findOrCreate('/catalog/merchandise-products', search(merchandiseName),
    row => row.canonicalName === merchandiseName && row.categoryId === category.id,
    { categoryId: category.id, canonicalName: merchandiseName, preferredComparisonBasis: 'PerKg' });
  const product = await findOrCreate('/catalog/products', search(productName),
    row => row.canonicalName === productName && row.merchandiseProductId === merchandise.id,
    { canonicalName: productName, merchandiseProductId: merchandise.id });
  const productPath = `/catalog/products/${product.id}`;
  const format = (await get(productPath)).formats.find(row => row.netQuantity === 400 && row.drainedQuantity === 240)
    ?? await post(`${productPath}/formats`, { netQuantity: 400, netUnit: 'g', drainedQuantity: 240, drainedUnit: 'g',
      saleUnit: 'pz', validFrom: '2020-01-01' });

  const merchants = [
    { name: 'Market Alfa', storeCode: 'UIA', address: 'Via del Mercato 12' },
    { name: 'Market Beta', storeCode: 'UIB', address: 'Via della Piazza 8' },
    { name: 'Market Gamma', storeCode: 'UIG', address: 'Viale dei Tigli 5' },
  ];
  for (const merchant of merchants) {
    const chain = await findOrCreate('/catalog/retail-chains', search(merchant.name), row => row.canonicalName === merchant.name,
      { canonicalName: merchant.name, country: 'IT' });
    merchant.store = await findOrCreate('/catalog/stores', `?chainId=${chain.id}`, row => row.storeCode === merchant.storeCode,
      { chainId: chain.id, storeCode: merchant.storeCode, address: merchant.address, city: 'Città Esempio', country: 'IT' });
  }
  await request(`${api}/contributions/Price`, { method: 'PUT', headers: key('price-opt-in'),
    json: { authorized: true, reason: 'Scenario sintetico UI' } });

  const header = (merchant, receiptNumber, date, total) => ({
    storeId: merchant.store.id, merchantName: merchant.name, merchantAddress: merchant.address,
    currency: 'EUR', purchaseDate: date, purchaseTime: '09:42:00', receiptNumber, declaredTotal: total,
  });
  const resolvedProduct = { resolutionChange: true, productId: product.id, formatId: format.id };
  const receiptPath = receipt => `/receipts/${receipt.receiptId}/drafts/${receipt.draftId}`;

  for (const [index, amount] of ['1.89', '1.99', '2.09'].entries()) {
    if (state.confirmed[index]?.revisionId) continue;
    if (!state.confirmed[index]) {
      const merchant = merchants[index];
      const day = purchaseDate(state.date, index);
      state.confirmed[index] = await post('/receipts', {
        header: header(merchant, `UI-10${index}`, day, amount),
        lines: [{ description: productName, kind: 'Product', quantity: '1', saleUnit: 'piece', unitPrice: amount,
          lineAmount: amount, ...resolvedProduct }],
      }, key(`receipt:${index}`));
      await save();
    }
    const receipt = state.confirmed[index];
    const confirmed = await post(`${receiptPath(receipt)}/confirm`, {}, {
      ...key(`confirm:${index}`), 'If-Match': `"${receipt.draftVersion}"`,
    });
    receipt.revisionId = confirmed.revisionId;
    await save();
  }

  if (!state.detailed) {
    const image = await syntheticImage(stack, playwrightModule, state.date);
    const hash = createHash('sha256').update(image).digest('hex');
    const stage = await request(`${api}/receipt-uploads/`, { method: 'POST', expected: 201,
      headers: key('detailed-upload'), json: {} });
    const staged = stage.headers.location;
    if (!state.pageEtag) {
      const status = await request(staged);
      const alreadyStaged = status.json().pages.find(page => page.pageIndex === 0 && page.sha256 === hash);
      if (alreadyStaged) state.pageEtag = status.headers.etag;
      else {
        const form = new FormData();
        form.append('file', new Blob([image], { type: 'image/png' }), 'receipt-synthetic.png');
        const uploaded = await request(`${staged}/pages/0`, { method: 'PUT', expected: 204,
          headers: { 'If-Match': status.headers.etag }, form });
        state.pageEtag = uploaded.headers.etag;
      }
      await save();
    }
    state.detailed = (await request(`${staged}/complete`, { method: 'POST', expected: 202,
      headers: { ...key('detailed-complete'), 'If-Match': state.pageEtag },
      json: { mode: 'Ai', pageHashes: [hash] } })).json();
    await save();
  }

  const detail = receiptPath(state.detailed);
  if (!state.detailEdited) {
    let job;
    for (let attempt = 0; attempt < 60; attempt++) {
      job = await get(`/jobs/${state.detailed.jobId}`);
      if (['Succeeded', 'Failed', 'Cancelled'].includes(job.status)) break;
      await delay(1000);
    }
    assert.equal(job?.status, 'Succeeded', 'fake extraction job');
    const extraction = await get(`${detail}/extraction`);
    assert.ok(extraction.review.warnings.includes('IncompleteCoverage'), 'fake extraction review warning');
    const draft = await request(api + detail);
    if (draft.json().header.receiptNumber !== 'UI-01') {
      await request(api + detail, { method: 'PATCH', headers: { 'If-Match': draft.headers.etag }, json: {
        header: header(merchants[0], 'UI-01', state.date, '12.49'),
        lines: receiptLines.map((line, index) => ({ ...line, kind: 'Product', saleUnit: 'piece',
          ...(index === 0 && resolvedProduct) })),
      } });
    }
    state.detailEdited = true;
    await save();
  }

  const draft = await get(detail);
  assert.ok(draft.images.length && draft.lines.length === receiptLines.length, 'visual receipt includes original and articles');
  const review = await get(`${detail}/review`);
  assert.ok(review.issues.length && !review.canConfirmNormally, 'visual receipt requires review');
  assert.ok((await get('/spending/summary')).currencies.some(row => row.currency === 'EUR' && row.totals.receiptCount >= 3),
    'confirmed spending is visible');
  const other = await login(stack, 'b');
  const market = (await other.request(`${api}/market/prices?merchandiseProductId=${merchandise.id}`)).json();
  assert.ok(market.observationCount >= 3, 'shared price observations are visible to the other synthetic workspace');
  await other.request(`${api}${detail}`, { expected: 404 });

  await writeJson(join(stack.dataDirectory, 'seed-ui.json'), { project: stack.project, detailedReceiptId: state.detailed.receiptId,
    confirmedReceiptIds: Object.values(state.confirmed).map(receipt => receipt.receiptId), productName, merchandiseName });
  console.log('Seed UI pronto: tre scontrini confermati, una bozza con originale sintetico e prezzi condivisi.');
}

try {
  const [path, playwrightModule] = process.argv.slice(2);
  await seed(await loadStack(path), playwrightModule);
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
