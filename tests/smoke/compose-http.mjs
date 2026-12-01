import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { setTimeout as delay } from 'node:timers/promises';
import { createHash, randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';

const [origin, accountAPath, accountBPath, project] = process.argv.slice(2);
const [accountA, accountB] = await Promise.all([accountAPath, accountBPath].map(async path => JSON.parse(await readFile(path, 'utf8'))));

function browser() {
  const cookies = new Map();
  const request = async (path, options = {}) => {
    const cookie = [...cookies].map(([name, value]) => name + '=' + value).join('; ');
    const response = await fetch(new URL(path, origin), {
      redirect: 'manual',
      ...options,
      headers: { ...(cookie && { cookie }), ...options.headers },
    });
    for (const header of response.headers.getSetCookie()) {
      const [name, value] = header.split(';', 1)[0].split('=');
      if (value) cookies.set(name, value);
      else cookies.delete(name);
    }
    return response;
  };
  return { request, cookies };
}

const a = browser();
const b = browser();
const anonymous = browser();

// Every client route of the app shell (src/frontend/src/app/routes.ts) must serve index.html on a deep link or refresh.
for (const shellRoute of ['/', '/accedi', '/catalogo', '/proposte', '/nutrizione', '/spesa', '/acquisti', '/mercato', '/impostazioni', '/revisione-catalogo', '/admin/ai']) {
  const response = await anonymous.request(shellRoute);
  assert.equal(response.status, 200, `app shell route ${shellRoute}`);
  assert.match(await response.text(), /<app-root|<ion-app|<base href/i, `app shell content ${shellRoute}`);
}
const api = '/api/v1';
const route = api + '/auth';
const path = name => route + '/' + name;
const csrf = async user => {
  const response = await user.request(path('csrf'));
  assert.equal(response.status, 200, 'CSRF issuance');
  return (await response.json()).requestToken;
};
const login = async (user, account) => {
  const token = await csrf(user);
  const response = await user.request(path('session'), {
    method: 'POST',
    headers: { 'content-type': 'application/json', 'X-CSRF-TOKEN': token, origin },
    body: JSON.stringify({ email: account.email, password: account.password }),
  });
  assert.equal(response.status, 204, 'Identity login');
  const cookie = response.headers.getSetCookie().find(line => line.startsWith('__Host-bbasket='));
  for (const attribute of ['secure', 'httponly', 'samesite=lax', 'path=/']) {
    assert.ok(cookie?.toLowerCase().includes('; ' + attribute), 'secure Identity cookie attribute missing');
  }
  const me = await user.request(path('me'));
  assert.equal(me.status, 200, 'anonymous status after login');
  assert.equal(me.headers.get('cache-control'), 'private, no-store');
  assert.ok((await me.json()).workspaceId === account.workspaceId, 'server-resolved workspace');
};

assert.equal((await anonymous.request('/')).status, 200, 'static PWA');
assert.equal((await anonymous.request(api + '/ready')).status, 200, 'scheduler-aware readiness');
assert.equal((await anonymous.request(path('me'))).status, 401, 'anonymous private call');
assert.equal((await anonymous.request(path('csrf'), {
  headers: { origin: 'https://unrelated.invalid' },
})).status, 403, 'wrong web origin');

await login(a, accountA);
await login(b, accountB);
assert.notEqual(accountA.workspaceId, accountB.workspaceId);
assert.equal((await a.request(path('session'), { method: 'DELETE' })).status, 400, 'logout without CSRF');

const create = await a.request(api + '/receipt-uploads/', {
  method: 'POST',
  headers: {
    'content-type': 'application/json',
    'Idempotency-Key': randomUUID(),
    'X-CSRF-TOKEN': await csrf(a),
  },
  body: '{}',
});
assert.equal(create.status, 201, 'open receipt upload');
const staged = create.headers.get('location');
assert.ok(staged?.startsWith(api + '/receipt-uploads/'));
const image = await readFile(new URL('../../src/frontend/public/icons/icon-192.png', import.meta.url));
const form = new FormData();
form.append('file', new Blob([image], { type: 'image/png' }), 'synthetic.png');
const page = staged + '/pages/0';
const uploaded = await a.request(page, {
  method: 'PUT',
  headers: { 'If-Match': create.headers.get('etag'), 'X-CSRF-TOKEN': await csrf(a) },
  body: form,
});
assert.equal(uploaded.status, 204, 'stage an original');
assert.equal((await b.request(staged)).status, 404, 'other workspace stage privacy');
assert.equal((await b.request(page)).status, 404, 'other workspace original privacy');
assert.equal((await anonymous.request(page)).status, 401, 'anonymous original privacy');
const download = await a.request(page);
assert.equal(download.status, 200, 'owner original access');
assert.equal(download.headers.get('cache-control'), 'private, no-store');
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const originalHash = sha256(image);
assert.equal(sha256(Buffer.from(await download.arrayBuffer())), originalHash, 'original bytes round-trip');

if (project) {
  const restart = spawnSync('docker', ['compose', '--project-name', project, 'restart', 'api']);
  assert.equal(restart.status, 0, 'temporary API restart');
  let ready = false;
  for (let attempt = 0; attempt < 15; attempt++) {
    try {
      ready = (await anonymous.request(api + '/ready', { signal: AbortSignal.timeout(2000) })).ok;
      if (ready) break;
    } catch {
      // The API may still be starting.
    }
    await delay(1000);
  }
  assert.ok(ready, 'readiness after API restart');
  assert.equal((await a.request(path('me'))).status, 200, 'session preserved across API restart');
  assert.equal((await a.request(page)).status, 200, 'original available across API restart');
  console.log('PASS existing session and stored original after API restart.');
}

const completed = await a.request(staged + '/complete', {
  method: 'POST',
  headers: {
    'content-type': 'application/json',
    'Idempotency-Key': randomUUID(),
    'If-Match': uploaded.headers.get('etag'),
    'X-CSRF-TOKEN': await csrf(a),
  },
  body: JSON.stringify({ mode: 'Ai', pageHashes: [originalHash] }),
});
assert.equal(completed.status, 202, 'complete staged upload in AI mode');
const { receiptId, draftId, draftVersion, jobId } = await completed.json();
assert.ok(jobId, 'completion creates a receipt extraction job');
const jobPath = api + '/jobs/' + jobId;
assert.equal(completed.headers.get('location'), jobPath);
assert.equal((await b.request(jobPath)).status, 404, 'other workspace job privacy');

let job;
for (let attempt = 0; attempt < 30; attempt++) {
  const response = await a.request(jobPath, { signal: AbortSignal.timeout(2000) });
  assert.equal(response.status, 200, 'owner job status');
  job = await response.json();
  if (['Succeeded', 'Failed', 'Cancelled'].includes(job.status)) break;
  await delay(1000);
}
assert.equal(job.status, 'Succeeded', `fake extraction job status (error: ${job.errorCode ?? 'none'})`);
assert.equal(job.attempt, 1, 'extraction succeeds on the first attempt');

const draftPath = `${api}/receipts/${receiptId}/drafts/${draftId}`;
const draftResponse = await a.request(draftPath);
assert.equal(draftResponse.status, 200, 'owner draft access');
const draft = await draftResponse.json();
assert.equal(draft.status, 'NeedsReview');
assert.equal(draft.draftVersion, draftVersion + 1, 'one worker update to the draft');
const extractionPath = draftPath + '/extraction';
const extractionResponse = await a.request(extractionPath);
assert.equal(extractionResponse.status, 200, 'owner extraction review access');
const extraction = await extractionResponse.json();
assert.equal(extraction.jobId, jobId);
assert.equal(extraction.appliedDraftVersion, draft.draftVersion);
assert.equal(extraction.coverageComplete, false);
assert.ok(extraction.review.warnings.includes('IncompleteCoverage'));
assert.equal((await b.request(extractionPath)).status, 404, 'other workspace extraction privacy');
console.log('PASS upload completion, Quartz job, fake extraction review and extraction isolation.');

const old = a.cookies.get('__Host-bbasket');
assert.ok(old);
const logout = await a.request(path('session'), {
  method: 'DELETE',
  headers: { 'X-CSRF-TOKEN': await csrf(a), origin },
});
assert.equal(logout.status, 204, 'logout');
assert.equal((await anonymous.request(path('me'), {
  headers: { cookie: '__Host-bbasket=' + old },
})).status, 401, 'replay of revoked session');
assert.equal((await b.request(path('me'))).status, 200, 'unrelated principal session');
console.log('PASS PWA, readiness, Identity, CSRF, wrong origin, synthetic A/B storage isolation, original checksum and logout replay');
