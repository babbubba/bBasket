import { inject, Injectable, signal } from '@angular/core';
import { getRetailChain, getStore } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { describeStore } from '../receipts/store-text';

/** Cache per componente di insegne e punti vendita globali, così gli elenchi mostrano nomi e non identificatori. */
@Injectable()
export class RetailerDirectory {
  private readonly client = inject(ReceiptClient);
  private readonly pending = new Set<string>();
  readonly chains = signal<ReadonlyMap<string, RetailChainView | null>>(new Map());
  readonly stores = signal<ReadonlyMap<string, StoreView | null>>(new Map());

  async ensureStores(ids: Iterable<string | null | undefined>): Promise<void> {
    const wanted = this.fresh(ids, this.stores());
    if (!wanted.length) return;
    const loaded = await Promise.all(wanted.map(async id => {
      try { return [id, (await this.client.read(getStore({ ...this.client.options(), path: { id } }))).data] as const; }
      catch { return [id, null] as const; }
    }));
    this.stores.update(current => new Map([...current, ...loaded]));
    wanted.forEach(id => this.pending.delete(id));
    await this.ensureChains(loaded.map(([, store]) => store?.chainId));
  }

  async ensureChains(ids: Iterable<string | null | undefined>): Promise<void> {
    const wanted = this.fresh(ids, this.chains());
    if (!wanted.length) return;
    const loaded = await Promise.all(wanted.map(async id => {
      try { return [id, (await this.client.read(getRetailChain({ ...this.client.options(), path: { id } }))).data] as const; }
      catch { return [id, null] as const; }
    }));
    this.chains.update(current => new Map([...current, ...loaded]));
    wanted.forEach(id => this.pending.delete(id));
  }

  remember(store: StoreView): void {
    this.stores.update(current => new Map(current).set(store.id, store));
  }

  chainName(id: string | null | undefined): string {
    if (!id) return '';
    const chain = this.chains().get(id);
    return chain === undefined ? 'Caricamento…' : chain?.canonicalName ?? 'Insegna non disponibile';
  }

  /** «Insegna · indirizzo, città (codice)» oppure un segnaposto finché il record non è stato letto. */
  storeLabel(id: string | null | undefined): string {
    if (!id) return '';
    const store = this.stores().get(id);
    if (store === undefined) return 'Caricamento…';
    if (!store) return 'Punto vendita non disponibile';
    return `${this.chainName(store.chainId)} · ${describeStore(store)}`;
  }

  private fresh(ids: Iterable<string | null | undefined>, known: ReadonlyMap<string, unknown>): string[] {
    const wanted = [...new Set([...ids].filter((id): id is string => !!id))].filter(id => !known.has(id) && !this.pending.has(id));
    wanted.forEach(id => this.pending.add(id));
    return wanted;
  }
}
