import { DestroyRef, inject } from '@angular/core';

/** Una richiesta avviata da {@link LatestRequest}: vale solo finché nessuna richiesta più recente l'ha sostituita. */
export interface RequestTicket {
  readonly signal: AbortSignal;
  current(): boolean;
}

/**
 * Tiene valida soltanto l'ultima richiesta di una sequenza (cambio filtri, «Carica altri», ordinamento, ricarica):
 * avviarne una nuova annulla quella in volo, e una risposta arrivata dopo la sostituzione va scartata da chi la riceve
 * controllando `current()`. Annulla tutto (anche un'attesa di {@link LatestRequest.debounce}) alla distruzione del componente.
 */
export class LatestRequest {
  private controller: AbortController | null = null;
  private sequence = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor(destroy: DestroyRef) {
    destroy.onDestroy(() => this.cancel());
  }

  begin(): RequestTicket {
    clearTimeout(this.timer);
    this.controller?.abort();
    const controller = new AbortController();
    const id = ++this.sequence;
    this.controller = controller;
    return { signal: controller.signal, current: () => id === this.sequence && !controller.signal.aborted };
  }

  /** Invalida la richiesta in volo (e l'eventuale attesa) senza avviarne un'altra. */
  cancel(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    this.sequence += 1;
    this.controller?.abort();
    this.controller = null;
  }

  /**
   * Esegue `work` dopo una pausa (per esempio di digitazione): ogni chiamata invalida subito la richiesta in volo e
   * l'attesa precedente, così una risposta vecchia non può più sovrascrivere il filtro appena cambiato.
   */
  debounce(work: () => void, delay = 300): void {
    this.cancel();
    this.timer = setTimeout(() => {
      this.timer = undefined;
      work();
    }, delay);
  }
}

/** Da chiamare in un contesto di iniezione (campo o costruttore del componente). */
export function latestRequest(): LatestRequest {
  return new LatestRequest(inject(DestroyRef));
}

/** Opzioni della richiesta generata con il segnale di annullamento del ticket in aggiunta a quello del client. */
export function withTicket<T extends { signal: AbortSignal }>(options: T, ticket: RequestTicket): T {
  return { ...options, signal: AbortSignal.any([options.signal, ticket.signal]) };
}
