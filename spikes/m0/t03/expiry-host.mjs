import { strict as assert } from 'node:assert';
import { setTimeout as delay } from 'node:timers/promises';
const api = 'https://127.0.0.1:5443';
const login = () => fetch(api + '/identity/login', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ email: 'a@t03.invalid', password: process.env.T03_PASSWORD_A }),
});
const initial = await login();
assert.equal(initial.status, 200);
const { accessToken, expiresIn } = await initial.json();
assert.equal(expiresIn, 3);
const auth = { headers: { authorization: 'Bearer ' + accessToken } };
assert.equal((await fetch(api + '/api/me', auth)).status, 204);
await delay(3200);
assert.equal((await fetch(api + '/api/me', auth)).status, 401);
assert.equal((await login()).status, 200);
console.log('EXPIRY PASS previously accepted 3 s token returned 401, new login 200');
