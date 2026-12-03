import { Component, effect, inject, model, signal, untracked } from '@angular/core';
import { listRetailChains, listStores } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { latestRequest, withTicket } from '../shared/latest-request';
import { storeLabel } from './price-display';
import { explainPriceProblem } from './price-text';

/**
 * Filtro insegna e punto vendita verificati del catalogo: due campi che si inseriscono nella griglia dei filtri della pagina.
 * L'insegna può arrivare dal genitore (filtri dell'indirizzo) o dall'utente: in entrambi i casi si caricano i suoi punti vendita.
 */
@Component({
  selector: 'bb-retailer-filter',
  template: `
    <label class="field">Insegna
      <select #chain [value]="chainId()" (change)="changeChain(chain.value)">
        <option value="">Tutte le insegne</option>
        @for (row of chains(); track row.id) { <option [value]="row.id" [selected]="row.id === chainId()">{{ row.canonicalName }}</option> }
      </select>
    </label>
    @if (chainId()) {
      <label class="field">Punto vendita
        <select #store [value]="storeId()" (change)="storeId.set(store.value)">
          <option value="">Tutti i punti vendita dell’insegna</option>
          @for (row of stores(); track row.id) { <option [value]="row.id" [selected]="row.id === storeId()">{{ storeLabel(row) }}</option> }
        </select>
      </label>
    }
    @if (feedback()) { <p class="retailer-note" role="alert">{{ feedback() }}</p> }
  `,
  styles: `
    :host { display: contents; }
    .field { margin: 0; min-width: 0; font-weight: 600; }
    .field select { font-weight: 400; min-width: 0; }
    .retailer-note { grid-column: 1 / -1; margin: 0; }
  `,
})
export class RetailerFilter {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private readonly chainRequests = latestRequest();
  private readonly storeRequests = latestRequest();
  readonly chainId = model('');
  readonly storeId = model('');
  protected readonly chains = signal<RetailChainView[]>([]);
  protected readonly stores = signal<StoreView[]>([]);
  protected readonly feedback = signal('');
  protected readonly storeLabel = storeLabel;

  constructor() {
    effect(() => {
      const owner = this.session.principal()?.workspaceId;
      untracked(() => {
        if (owner) void this.loadChains();
        else this.chainRequests.cancel();
      });
    });
    effect(() => {
      const chainId = this.chainId();
      untracked(() => void this.loadStores(chainId));
    });
  }

  /** Scelta dell'utente: un'altra insegna azzera il punto vendita. */
  protected changeChain(chainId: string): void {
    this.chainId.set(chainId);
    this.storeId.set('');
  }

  private async loadStores(chainId: string): Promise<void> {
    this.stores.set([]);
    this.feedback.set('');
    if (!chainId) {
      this.storeRequests.cancel();
      return;
    }
    const ticket = this.storeRequests.begin();
    try {
      const { data } = await this.client.read(listStores({ ...withTicket(this.client.options(), ticket), query: { chainId, limit: 100 } }));
      if (ticket.current()) this.stores.set(data);
    } catch (error) {
      if (ticket.current()) this.feedback.set('Punti vendita non disponibili: ' + explainPriceProblem(error));
    }
  }

  private async loadChains(): Promise<void> {
    const ticket = this.chainRequests.begin();
    try {
      const { data } = await this.client.read(listRetailChains({ ...withTicket(this.client.options(), ticket), query: { limit: 100 } }));
      if (ticket.current()) this.chains.set(data);
    } catch (error) {
      if (ticket.current()) this.feedback.set('Insegne non disponibili: ' + explainPriceProblem(error));
    }
  }
}
