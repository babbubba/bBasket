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

const messages: Record<number, string> = {
  0: 'Connessione interrotta. Puoi riprovare.',
  401: 'Sessione scaduta. Accedi di nuovo.',
  403: 'Non hai i permessi per questa operazione.',
  404: 'Questo elemento non è disponibile.',
  409: 'Operazione in conflitto con lo stato corrente. Controlla lo scontrino e riprova.',
  412: 'La versione è cambiata. Ricarica lo scontrino prima di modificare la bozza.',
  413: 'L’immagine o il gruppo di immagini supera il limite di caricamento.',
  415: 'Formato immagine non supportato. Scegli JPEG, PNG o WebP.',
  422: 'Controlla i dati inseriti e le anomalie prima di riprovare.',
  503: 'Servizio temporaneamente non disponibile. Puoi riprovare.',
};

export function explain(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  switch (error.code) {
    case 'invalid_receipt_decimal': return 'Controlla quantità e importi. Il totale ammette due cifre decimali.';
    case 'invalid_receipt_header': return 'Controlla l’intestazione: la valuta va indicata con 3 lettere (per esempio EUR) e il fuso orario deve essere valido.';
    case 'confirmation_requires_review': return 'La bozza richiede una verifica prima della conferma.';
    case 'idempotency_in_progress': return 'Operazione ancora in corso. Attendi un momento e riprova.';
    case 'draft_not_editable': return 'La bozza non è più modificabile.';
    case 'extraction_required': return 'Serve un’estrazione dalle immagini per ricalcolare i suggerimenti.';
    case 'recompute_in_progress': return 'Un ricalcolo dei suggerimenti è già in corso. Attendi il termine.';
    case 'unknown_receipt_line': return 'La riga non esiste più. Ricarica lo scontrino.';
    case 'invalid_product_link': return 'Il prodotto o il formato scelto non è verificato.';
    case 'draft_version_mismatch': return 'La bozza è cambiata. Ricarica lo scontrino e riprova.';
    case 'invalid_page_manifest': return 'Le pagine caricate sono cambiate. Controlla l’ordine delle immagini.';
    default: return messages[error.status] ?? 'Operazione non riuscita. Puoi riprovare.';
  }
}

@Injectable()
export class ReceiptClient {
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
