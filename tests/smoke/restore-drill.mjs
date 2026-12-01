// Synthetic data for the backup/restore drill (T34). Modes:
//   node restore-drill.mjs seed   <origin> <state.json> <curator.json> <owner.json> <keeper.json>
//   node restore-drill.mjs verify <origin> <state.json> <curator.json> <owner.json> <keeper.json>
// The account files are the private provisioning JSON files of the stack; <state.json> must live in the same private
// directory because it keeps a session cookie. Nothing here is a real receipt or photo: the stored image is the app icon.
import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';

const [mode, origin, statePath, curatorPath, ownerPath, keeperPath] = process.argv.slice(2);
const [curatorAccount, ownerAccount, keeperAccount] = await Promise.all(
  [curatorPath, ownerPath, keeperPath].map(async path => JSON.parse(await readFile(path, 'utf8'))));
const api = '/api/v1';
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');

function browser() {
  const cookies = new Map();
  const request = async (path, options = {}) => {
    const cookie = [...cookies].map(([name, value]) => name + '=' + value).join('; ');
    const response = await fetch(new URL(path, origin), { redirect: 'manual', ...options, headers: { ...(cookie && { cookie }), ...options.headers } });
    for (const header of response.headers.getSetCookie()) {
      const [name, value] = header.split(';', 1)[0].split('=');
      if (value) cookies.set(name, value); else cookies.delete(name);
    }
    return response;
  };
  const csrf = async () => (await (await request(api + '/auth/csrf')).json()).requestToken;
  const send = async (method, path, body, headers = {}) => request(path, {
    method,
    headers: { 'content-type': 'application/json', 'Idempotency-Key': randomUUID(), 'X-CSRF-TOKEN': await csrf(), ...headers },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  return { cookies, request, csrf, send };
}

async function login(account) {
  const user = browser();
  const response = await user.request(api + '/auth/session', {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'X-CSRF-TOKEN': await user.csrf(), origin },
    body: JSON.stringify({ email: account.email, password: account.password }),
  });
  assert.equal(response.status, 204, 'login');
  return user;
}

async function json(response, expected) {
  const text = await response.text();
  assert.equal(response.status, expected, `${response.url} -> ${response.status}`);
  return text ? JSON.parse(text) : undefined;
}

async function createReceipt(user, store, line, number) {
  const created = await json(await user.send('POST', api + '/receipts', {
    header: { storeId: store, merchantName: 'Synthetic shop', merchantAddress: 'Synthetic location', purchaseDate: '2026-11-30',
      currency: 'EUR', receiptNumber: number, declaredTotal: '3.00' },
    lines: [line],
  }), 201);
  const draft = await json(await user.request(`${api}/receipts/${created.receiptId}/drafts/${created.draftId}`), 200);
  return { receiptId: created.receiptId, draftId: created.draftId, version: draft.draftVersion };
}

async function confirm(user, receipt) {
  return json(await user.send('POST', `${api}/receipts/${receipt.receiptId}/drafts/${receipt.draftId}/confirm`, {},
    { 'If-Match': `"${receipt.version}"` }), 201);
}

const marketCount = async (user, productId) =>
  (await json(await user.request(`${api}/market/prices?productId=${productId}`), 200)).observationCount;
const sources = async user => (await json(await user.request(`${api}/contributions/price-sources?limit=100`), 200)).items;
const priceAuthorization = async user =>
  (await json(await user.request(api + '/contributions'), 200)).find(row => row.type === 'Price');
const countBy = (rows, key) => rows.reduce((acc, row) => ({ ...acc, [row[key]]: (acc[row[key]] ?? 0) + 1 }), {});

if (mode === 'seed') {
  const curator = await login(curatorAccount);
  const owner = await login(ownerAccount);
  const keeper = await login(keeperAccount);
  const suffix = randomUUID().slice(0, 8);

  const chain = await json(await curator.send('POST', api + '/catalog/retail-chains', { canonicalName: `Drill chain ${suffix}`, country: 'IT' }), 201);
  const store = await json(await curator.send('POST', api + '/catalog/stores',
    { chainId: chain.id, storeCode: 'S' + suffix, address: 'Via Prova 1', city: 'Prova' }), 201);
  const product = await json(await curator.send('POST', api + '/catalog/products', { canonicalName: `Drill product ${suffix}` }), 201);
  const format = await json(await curator.send('POST', `${api}/catalog/products/${product.id}/formats`,
    { netQuantity: 400, netUnit: 'g', drainedQuantity: 300, drainedUnit: 'g', saleUnit: 'pz', validFrom: '2026-01-01' }), 201);
  const line = amount => ({ description: `Drill product ${suffix}`, kind: 'Product', quantity: '1', saleUnit: 'piece', unitPrice: amount,
    lineAmount: amount, resolutionChange: true, productId: product.id, formatId: format.id });

  for (const user of [owner, keeper]) {
    await json(await user.send('PUT', api + '/contributions/Price', { authorized: true }), 200);
    const receipt = await createReceipt(user, store.id, line('3.00'), randomUUID().replaceAll('-', ''));
    await confirm(user, receipt);
  }
  assert.equal(await marketCount(keeper, product.id), 2, 'two published observations before revocation');

  // The owner stores an original (staged upload completed in manual mode) and then revokes the Price contribution.
  const image = await readFile(new URL('../../src/frontend/public/icons/icon-192.png', import.meta.url));
  const stage = await owner.send('POST', api + '/receipt-uploads/', {});
  assert.equal(stage.status, 201, 'open upload');
  const location = stage.headers.get('location');
  const form = new FormData();
  form.append('file', new Blob([image], { type: 'image/png' }), 'synthetic.png');
  const put = await owner.request(location + '/pages/0', { method: 'PUT', headers: { 'If-Match': stage.headers.get('etag'), 'X-CSRF-TOKEN': await owner.csrf() }, body: form });
  assert.equal(put.status, 204, 'stage original');
  const stored = await json(await owner.send('POST', location + '/complete', {
    mode: 'Manual', pageHashes: [sha256(image)],
    receipt: { header: { merchantName: 'Synthetic shop', merchantAddress: 'Synthetic location', purchaseDate: '2026-11-30', currency: 'EUR',
      receiptNumber: randomUUID().replaceAll('-', ''), declaredTotal: '2.50' },
      lines: [{ description: 'Fixture', kind: 'Product', quantity: '1', unitPrice: '2.50', lineAmount: '2.50' }] },
  }, { 'If-Match': put.headers.get('etag') }), 201);
  const draft = await json(await owner.request(`${api}/receipts/${stored.receiptId}/drafts/${stored.draftId}`), 200);
  const imageHref = draft.images[0].href;
  const download = await owner.request(imageHref);
  assert.equal(download.status, 200, 'stored original readable');
  assert.equal(download.headers.get('cache-control'), 'private, no-store');
  assert.equal(sha256(Buffer.from(await download.arrayBuffer())), sha256(image));

  await json(await owner.send('PUT', api + '/contributions/Price', { authorized: false }), 200);
  const ownerSources = await sources(owner);
  const keeperSources = await sources(keeper);
  assert.ok(!ownerSources.some(row => row.published), 'owner has no published source after revocation');
  assert.ok(keeperSources.some(row => row.published), 'keeper source stays published');
  assert.equal(await marketCount(keeper, product.id), 1, 'only the keeper observation remains');

  await writeFile(statePath, JSON.stringify({
    productId: product.id, imageHref, imageSha256: sha256(image), ownerCookie: owner.cookies.get('__Host-bbasket'),
    ownerReceiptId: stored.receiptId, ownerSourceStatuses: countBy(ownerSources, 'status'),
    keeperSourceStatuses: countBy(keeperSources, 'status'), marketCount: 1,
  }, null, 2));
  console.log(`PASS seeded: owner sources ${JSON.stringify(countBy(ownerSources, 'status'))}, keeper sources ${JSON.stringify(countBy(keeperSources, 'status'))}, market observations 1, stored original ${sha256(image).slice(0, 12)}...`);
} else if (mode === 'verify') {
  const state = JSON.parse(await readFile(statePath, 'utf8'));
  const anonymous = browser();
  assert.equal((await anonymous.request(api + '/ready')).status, 200, 'readiness after restore');

  // The protected key ring was restored with the volume: the session issued before the backup is still accepted.
  const replay = await anonymous.request(api + '/auth/me', { headers: { cookie: '__Host-bbasket=' + state.ownerCookie } });
  assert.equal(replay.status, 200, 'pre-backup session cookie accepted after restore (key ring restored)');

  const owner = await login(ownerAccount);
  const keeper = await login(keeperAccount);
  assert.equal((await priceAuthorization(owner)).isAuthorized, false, 'owner Price authorization is still revoked');
  assert.equal((await priceAuthorization(keeper)).isAuthorized, true, 'keeper Price authorization is unchanged');
  const ownerSources = await sources(owner);
  const keeperSources = await sources(keeper);
  assert.ok(!ownerSources.some(row => row.published), 'revoked sources were not reactivated');
  assert.deepEqual(countBy(ownerSources, 'status'), state.ownerSourceStatuses, 'owner source statuses unchanged');
  assert.deepEqual(countBy(keeperSources, 'status'), state.keeperSourceStatuses, 'keeper source statuses unchanged');
  assert.equal(await marketCount(keeper, state.productId), state.marketCount, 'market observations unchanged');

  const download = await owner.request(state.imageHref);
  assert.equal(download.status, 200, 'stored original readable after restore');
  assert.equal(download.headers.get('cache-control'), 'private, no-store');
  assert.equal(sha256(Buffer.from(await download.arrayBuffer())), state.imageSha256, 'original bytes identical after restore');
  assert.equal((await keeper.request(state.imageHref)).status, 404, 'other workspace still cannot read the original');
  assert.equal((await keeper.request(`${api}/receipts/${state.ownerReceiptId}`)).status, 404, 'other workspace still cannot read the receipt');
  console.log('PASS verified after restore: session replay, revoked Price authorization and sources, market count, original bytes, isolation.');
} else {
  throw new Error('Usage: restore-drill.mjs seed|verify <origin> <state.json> <curator.json> <owner.json> <keeper.json>');
}
