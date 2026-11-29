import { strict as assert } from 'node:assert';
import { createHash } from 'node:crypto';

const base = 'https://127.0.0.1:5443';
const origin = 'https://localhost';
const route = (path, args) => fetch(base + path, args);
const json = body => ({ method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
const login = (account, mode = '', origin = base, csrfHeaders = {}) => {
  const options = json({
    email: account + '@t03.invalid',
    password: process.env['T03_PASSWORD_' + account.toUpperCase()],
  });
  if (mode) options.headers = { ...options.headers, origin, ...csrfHeaders };
  return route('/identity/login' + mode, options);
};
function bearer(token, opts = {}) {
  return { ...opts, headers: { ...opts.headers, origin, authorization: 'Bearer ' + token } };
}
function result(id, value) {
  console.log(id + ' PASS ' + value);
}

for (const [candidate, allowed] of [[origin, true], ['https://example.invalid', false]]) {
  const res = await route('/api/upload', { method: 'OPTIONS', headers: {
    origin: candidate, 'access-control-request-method': 'POST',
    'access-control-request-headers': 'authorization,content-type'
  }});
  assert.equal(res.status, 204);
  assert.equal(res.headers.get('access-control-allow-origin'), allowed ? origin : null);
}
result('HTTPS-CORS', 'validated TLS and exact origin');

assert.equal((await route('/api/me')).status, 401);
assert.equal((await route('/identity/register', json({}))).status, 404);
const a = await login('a');
const b = await login('b');
assert.equal(a.status, 200);
assert.equal(b.status, 200);
const { accessToken, expiresIn } = await a.json();
const other = (await b.json()).accessToken;
assert.equal(expiresIn, 900);
assert.ok(accessToken && other);
assert.equal((await route('/api/me', bearer(accessToken))).status, 204);
assert.equal((await route('/identity/refresh', json({ refreshToken: 'placeholder' }))).status, 404);
result('IDENTITY', 'anonymous 401, register 404, two logins, TTL 900 s, refresh route 404');

const image = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+PkfgAAAAASUVORK5CYII=', 'base64');
const payload = new FormData();
payload.append('image', new Blob([image], { type: 'image/png' }), 'synthetic.png');
const uploaded = await route('/api/upload', bearer(accessToken, { method: 'POST', body: payload }));
assert.equal(uploaded.status, 200);
const id = (await uploaded.json()).id;
const target = '/api/download/' + id;
const download = await route(target, bearer(accessToken));
assert.equal(download.status, 200);
assert.equal(download.headers.get('cache-control'), 'no-store');
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
assert.equal(sha(Buffer.from(await download.arrayBuffer())), sha(image));
assert.equal((await route(target, bearer(other))).status, 404);
assert.equal((await route(target)).status, 401);
result('FILE', 'one synthetic PNG multipart upload, exact download SHA-256, B 404, anonymous 401');

assert.equal((await login('b', '?useCookies=true', 'https://example.invalid')).status, 403);
assert.equal((await login('b', '?useCookies=true')).status, 400);
const loginCsrf = await route('/auth/csrf');
assert.equal(loginCsrf.status, 200);
const loginCookies = loginCsrf.headers.getSetCookie();
const loginCsrfCookieLine = loginCookies.find(line => line.startsWith('.AspNetCore.Antiforgery.'));
assert.ok(loginCsrfCookieLine.toLowerCase().includes('; secure'));
const web = await login('b', '?useCookies=true', base, {
  cookie: loginCsrfCookieLine.split(';')[0],
  requestverificationtoken: (await loginCsrf.json()).token,
});
assert.equal(web.status, 200);
const cookieLine = web.headers.getSetCookie().find(line => line.startsWith('.AspNetCore.Identity.Application='));
assert.ok(cookieLine);
for (const attr of ['; secure', '; httponly', '; samesite=strict']) assert.ok(cookieLine.toLowerCase().includes(attr));
const cookie = cookieLine.split(';')[0];
assert.equal((await route('/api/me', { headers: { cookie } })).status, 204);
assert.equal((await route('/api/logout', { method: 'POST', headers: { cookie } })).status, 400);
assert.equal((await route('/api/logout', { method: 'POST', headers: { cookie, authorization: 'Bearer invalid' } })).status, 401);
const csrf = await route('/api/csrf', { headers: { cookie } });
assert.equal(csrf.status, 200);
const csrfCookie = csrf.headers.getSetCookie().find(line => line.startsWith('.AspNetCore.Antiforgery.')).split(';')[0];
const csrfToken = (await csrf.json()).token;
assert.equal((await route('/api/logout', { method: 'POST', headers: { cookie: cookie + '; ' + csrfCookie, requestverificationtoken: csrfToken } })).status, 204);
assert.equal((await route('/api/me', { headers: { cookie } })).status, 401);
result('WEB-CSRF', 'secure HttpOnly SameSite=Strict cookie, cookie login and logout check CSRF, old cookie 401');

assert.equal((await route('/api/logout', bearer(accessToken, { method: 'POST' }))).status, 204);
assert.equal((await route('/api/me', bearer(accessToken))).status, 401);
result('BEARER-LOGOUT', 'old access token rejected; refresh route unavailable');
