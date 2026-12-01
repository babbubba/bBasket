import assert from 'node:assert/strict';
import { createHash, X509Certificate } from 'node:crypto';
import { access, readFile, rename, writeFile } from 'node:fs/promises';
import { request as httpsRequest } from 'node:https';
import { dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

export const api = '/api/v1';

export async function readJson(path) {
  const contents = await readFile(path, 'utf8');
  try { return JSON.parse(contents.replace(/^\uFEFF/, '')); }
  catch { throw new Error('Invalid local UI stack JSON.'); }
}

export async function writeJson(path, data) {
  const pending = `${path}.pending`;
  await writeFile(pending, `${JSON.stringify(data, null, 2)}\n`);
  await rename(pending, path);
}

export async function loadStack(path) {
  if (!path) throw new Error('Provide the stack.json path printed by Start-UiStack.ps1.');
  const { project, port } = await readJson(path);
  assert.match(project, /^bbasket-ui-[a-f0-9]{12}$/, 'isolated UI project');
  assert.ok(Number.isInteger(port) && port >= 1024 && port <= 65535, 'isolated UI port');
  const dataDirectory = join(dirname(resolve(path)), project);
  const ca = await readFile(join(dataDirectory, 'secrets', 'tls-root.pem'));
  return { project, port, dataDirectory, ca, origin: `https://localhost:${port}` };
}

export async function loadAccount(stack, name) {
  assert.ok(name === 'a' || name === 'b', 'synthetic account key');
  const account = await readJson(join(stack.dataDirectory, `account-${name}.json`));
  // The account only belongs to this project, and the password must never appear in assertion output.
  assert.ok(account.email === `${name}@ui-redesign.invalid` && typeof account.password === 'string'
    && account.workspaceId && Array.isArray(account.capabilities), 'invalid synthetic account file');
  return account;
}

function send(stack, pathname, method, headers, body) {
  return new Promise((resolveResponse, reject) => {
    const request = httpsRequest({
      hostname: '127.0.0.1', servername: 'localhost', port: stack.port, path: pathname,
      headers: { host: `localhost:${stack.port}`, ...headers },
      method, ca: stack.ca, rejectUnauthorized: true, signal: AbortSignal.timeout(20_000),
    }, response => {
      const chunks = [];
      response.on('data', chunk => chunks.push(chunk));
      response.on('error', reject);
      response.on('end', () => resolveResponse({ status: response.statusCode, headers: response.headers,
        json() {
          try { return JSON.parse(Buffer.concat(chunks).toString('utf8')); }
          catch { throw new Error(`${method} ${pathname.split('?', 1)[0]}: expected an API JSON response.`); }
        } }));
    });
    request.on('error', reject);
    request.end(body);
  });
}

export function createUiClient(stack) {
  const cookies = new Map();
  let token;

  async function request(path, { method = 'GET', json, form, headers = {}, expected = 200 } = {}) {
    const url = new URL(path, stack.origin);
    assert.ok(url.origin === stack.origin && url.pathname.startsWith(`${api}/`), 'route must be a local bBasket API');
    const writes = method !== 'GET';
    if (writes && !token) token = (await request(`${api}/auth/csrf`)).json().requestToken;
    const cookie = [...cookies.values()].join('; ');
    let body;
    if (form) {
      const encoded = new Response(form);
      body = Buffer.from(await encoded.arrayBuffer());
      headers = { 'content-type': encoded.headers.get('content-type'), ...headers };
    } else if (json !== undefined) {
      body = Buffer.from(JSON.stringify(json));
      headers = { 'content-type': 'application/json', ...headers };
    }
    const response = await send(stack, url.pathname + url.search, method, {
      ...(cookie && { cookie }), ...(body && { 'content-length': body.length }),
      ...(writes && { origin: stack.origin, 'X-CSRF-TOKEN': token }), ...headers,
    }, body);
    for (const header of response.headers['set-cookie'] ?? []) {
      const entry = header.split(';', 1)[0];
      const split = entry.indexOf('=');
      if (split < 1) continue;
      const name = entry.slice(0, split);
      if (entry.slice(split + 1)) cookies.set(name, entry);
      else cookies.delete(name);
    }
    if (![expected].flat().includes(response.status)) {
      let code;
      try { code = response.json().code; } catch { /* No JSON problem detail. */ }
      const problem = typeof code === 'string' && /^[a-z0-9_]{1,60}$/i.test(code) ? ` (${code})` : '';
      throw new Error(`${method} ${url.pathname}: HTTP ${response.status}${problem}.`);
    }
    return response;
  }

  async function signIn(account) {
    const response = await request(`${api}/auth/session`, { method: 'POST', expected: [204, 401],
      json: { email: account.email, password: account.password } });
    if (response.status === 401) return false;
    token = undefined; // Antiforgery request tokens are bound to the identity.
    const principal = (await request(`${api}/auth/me`)).json();
    assert.ok(principal.workspaceId === account.workspaceId, 'unexpected synthetic workspace');
    assert.deepEqual([...principal.capabilities].sort(), [...account.capabilities].sort(), 'unexpected account capabilities');
    return true;
  }

  return { request, signIn };
}

export async function launchChrome(playwrightModule, stack) {
  const defaultModule = join(process.env.LOCALAPPDATA, 'bBasket', 'private', 'ui-redesign', 'tools',
    'node_modules', 'playwright-core', 'index.mjs');
  const modulePath = resolve(playwrightModule ?? process.env.PLAYWRIGHT_MODULE ?? defaultModule);
  try { await access(modulePath); }
  catch { throw new Error('Provide the path to the installed Playwright module (playwright-core/index.mjs).'); }
  const { chromium } = await import(pathToFileURL(modulePath));
  const args = [];
  if (stack) {
    const pem = await readFile(join(stack.dataDirectory, 'secrets', 'tls-certificate.pem'));
    const key = new X509Certificate(pem).publicKey.export({ type: 'spki', format: 'der' });
    args.push(`--ignore-certificate-errors-spki-list=${createHash('sha256').update(key).digest('base64')}`);
  }
  const executablePath = process.env.BBASKET_CHROMIUM_PATH;
  return chromium.launch({ args, ...(executablePath ? { executablePath } : { channel: 'chrome' }) });
}
