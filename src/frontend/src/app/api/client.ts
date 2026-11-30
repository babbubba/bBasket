import { createClient } from './generated/client';

const client = createClient({
  baseUrl: window.location.origin,
  credentials: 'same-origin',
  mode: 'same-origin',
  redirect: 'error',
  cache: 'no-store',
  headers: { Accept: 'application/json' },
});

export function apiRequest(signal?: AbortSignal, timeout = 12_000) {
  const deadline = AbortSignal.timeout(timeout);
  return { client, signal: signal ? AbortSignal.any([signal, deadline]) : deadline };
}
