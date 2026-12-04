import { DestroyRef, inject, Injectable } from '@angular/core';
import { Router } from '@angular/router';
import { apiRequest } from '../api/client';
import { getCsrf } from '../api/generated/sdk.gen';
import { Session } from '../auth/session';

/** Membri aggiuntivi, non sensibili, di una risposta problem: l'elemento della proposta in conflitto, i record candidati, lo scontrino. */
export interface ProblemExtras {
  readonly key?: string;
  readonly candidateIds?: readonly string[];
  readonly receiptId?: string;
}

/** Risposta non riuscita del server: stato HTTP, codice problem (vuoto se il server non ne dà uno) e membri aggiuntivi. */
export class RequestFailed extends Error {
  constructor(readonly status: number, readonly code = '', readonly problem: ProblemExtras = {}) { super(code); }
}

function problemExtras(error: unknown): ProblemExtras {
  if (!error || typeof error !== 'object') return {};
  const body = error as Record<string, unknown>;
  const text = (value: unknown) => typeof value === 'string' && value ? value : undefined;
  const ids = Array.isArray(body['candidateIds']) ? body['candidateIds'].filter((id): id is string => typeof id === 'string') : undefined;
  return { key: text(body['key']), candidateIds: ids, receiptId: text(body['receiptId']) };
}

/**
 * Client HTTP condiviso dalle pagine: annulla le richieste alla distruzione del componente che lo fornisce, trasforma ogni
 * risposta non riuscita in {@link RequestFailed}, gestisce la sessione scaduta (401) e, per le scritture, token CSRF,
 * `If-Match` (ETag) e `Idempotency-Key` stabile finché l'operazione non riesce o viene rifiutata.
 */
@Injectable()
export class ApiClient {
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly controller = new AbortController();
  private readonly keys = new Map<string, string>();

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.controller.abort();
      this.keys.clear();
    });
  }

  options = (timeout?: number) => apiRequest(this.controller.signal, timeout);

  async read<T>(request: Promise<{ data?: T; error?: unknown; response?: Response }>) {
    const result = await request;
    this.check(result.response, result.error);
    return { data: result.data as T, etag: result.response?.headers.get('ETag') ?? '',
      location: result.response?.headers.get('Location') ?? '' };
  }

  async mutate<T>(operation: unknown, etag: string | undefined,
    request: (headers: Record<string, string>) => Promise<{ data?: T; error?: unknown; response?: Response }>) {
    const token = (await this.read(getCsrf(this.options()))).data.requestToken;
    const identity = operation === undefined ? undefined : JSON.stringify(operation);
    const headers: Record<string, string> = { 'X-CSRF-TOKEN': token };
    if (etag !== undefined) headers['If-Match'] = etag;
    if (identity !== undefined) {
      const key = this.keys.get(identity) ?? crypto.randomUUID();
      this.keys.set(identity, key);
      headers['Idempotency-Key'] = key;
    }
    try {
      const result = await this.read(request(headers));
      if (identity !== undefined) this.keys.delete(identity);
      return result;
    } catch (error) {
      if (identity !== undefined && error instanceof RequestFailed && error.status >= 400 && error.status < 500
        && error.code !== 'idempotency_in_progress') this.keys.delete(identity);
      throw error;
    }
  }

  /**
   * Ricerca in POST (filtri nel corpo, così il testo cercato non finisce in URL e log): è una lettura, ma il server chiede il
   * token CSRF per ogni POST. Nessun `Idempotency-Key` né `If-Match`. `signal` annulla anche la lettura del token.
   */
  async search<T>(signal: AbortSignal,
    request: (headers: { 'X-CSRF-TOKEN': string }) => Promise<{ data?: T; error?: unknown; response?: Response }>) {
    const options = this.options();
    const token = (await this.read(getCsrf({ ...options, signal: AbortSignal.any([options.signal, signal]) }))).data.requestToken;
    return this.read(request({ 'X-CSRF-TOKEN': token }));
  }

  versioned<T>(operation: unknown, etag: string,
    request: (headers: { 'X-CSRF-TOKEN': string; 'If-Match': string; 'Idempotency-Key': string }) =>
      Promise<{ data?: T; error?: unknown; response?: Response }>) {
    return this.mutate(operation, etag, headers => {
      const key = headers['Idempotency-Key'];
      const token = headers['X-CSRF-TOKEN'];
      if (!key || !token || !etag) throw new RequestFailed(412);
      return request({ 'If-Match': etag, 'Idempotency-Key': key, 'X-CSRF-TOKEN': token });
    });
  }

  async blob(href: string, signal: AbortSignal): Promise<Blob> {
    const url = new URL(href, window.location.origin);
    if (url.origin !== window.location.origin || !url.pathname.startsWith('/api/v1/receipt-images/')) {
      throw new RequestFailed(404);
    }
    const response = await fetch(url, {
      cache: 'no-store', credentials: 'same-origin', mode: 'same-origin', redirect: 'error',
      signal: AbortSignal.any([signal, this.controller.signal, AbortSignal.timeout(30_000)]),
    });
    this.check(response);
    return response.blob();
  }

  private check(response?: Response, error?: unknown): void {
    this.controller.signal.throwIfAborted();
    const status = response?.status ?? 0;
    if (status === 401) {
      this.keys.clear();
      this.controller.abort();
      this.session.expire();
      void this.router.navigateByUrl('/accedi', { replaceUrl: true });
    }
    if (!response?.ok) {
      const code = error && typeof error === 'object' && 'code' in error ? String(error.code) : '';
      throw new RequestFailed(status, code, problemExtras(error));
    }
  }
}
