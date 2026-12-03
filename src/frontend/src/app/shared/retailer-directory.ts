import { inject, Injectable, signal } from '@angular/core';
import { getRetailChain, getStore } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { describeStore } from './store-text';

/**
 * Cache per componente di insegne e punti vendita globali, così gli elenchi mostrano nomi e non identificatori.
 * Solo le letture riuscite restano in cache: un errore viene mostrato come «non disponibile» ma la richiesta successiva
 * dello stesso id riprova.
 */
@Injectable()
export class RetailerDirectory {
  private readonly client = inject(ReceiptClient);
  private readonly pending = new Set<string>();
  readonly chains = signal<ReadonlyMap<string, RetailChainView>>(new Map());
  readonly stores = signal<ReadonlyMap<string, StoreView>>(new Map());
  private readonly failed = signal<ReadonlySet<string>>(new Set());

  async ensureStores(ids: Iterable<string | null | undefined>): Promise<void> {
    const loaded = await this.load(this.fresh(ids, this.stores()), id => getStore({ ...this.client.options(), path: { id } }));
    if (loaded.length) this.stores.update(current => new Map([...current, ...loaded.map(store => [store.id, store] as const)]));
    await this.ensureChains(loaded.map(store => store.chainId));
  }

  async ensureChains(ids: Iterable<string | null | undefined>): Promise<void> {
    const loaded = await this.load(this.fresh(ids, this.chains()), id => getRetailChain({ ...this.client.options(), path: { id } }));
    if (loaded.length) this.chains.update(current => new Map([...current, ...loaded.map(chain => [chain.id, chain] as const)]));
  }

  remember(store: StoreView): void {
    this.stores.update(current => new Map(current).set(store.id, store));
    this.forget([store.id]);
  }

  chainName(id: string | null | undefined): string {
    if (!id) return '';
    const chain = this.chains().get(id);
    if (chain) return chain.canonicalName;
    return this.failed().has(id) ? 'Insegna non disponibile' : 'Caricamento…';
  }

  /** «Insegna · indirizzo, città (codice)» oppure un segnaposto finché il record non è stato letto. */
  storeLabel(id: string | null | undefined): string {
    if (!id) return '';
    const store = this.stores().get(id);
    if (store) return `${this.chainName(store.chainId)} · ${describeStore(store)}`;
    return this.failed().has(id) ? 'Punto vendita non disponibile' : 'Caricamento…';
  }

  private async load<T extends { id: string }>(ids: string[], read: (id: string) => Promise<{ data?: T; error?: unknown; response?: Response }>): Promise<T[]> {
    if (!ids.length) return [];
    const results = await Promise.allSettled(ids.map(async id => (await this.client.read(read(id))).data));
    ids.forEach(id => this.pending.delete(id));
    const loaded = results.flatMap(result => result.status === 'fulfilled' && result.value ? [result.value] : []);
    const missing = ids.filter((_, index) => results[index]?.status !== 'fulfilled');
    this.forget(loaded.map(item => item.id));
    if (missing.length) this.failed.update(current => new Set([...current, ...missing]));
    return loaded;
  }

  private forget(ids: readonly string[]): void {
    if (ids.some(id => this.failed().has(id))) this.failed.update(current => new Set([...current].filter(id => !ids.includes(id))));
  }

  private fresh(ids: Iterable<string | null | undefined>, known: ReadonlyMap<string, unknown>): string[] {
    const wanted = [...new Set([...ids].filter((id): id is string => !!id))].filter(id => !known.has(id) && !this.pending.has(id));
    wanted.forEach(id => this.pending.add(id));
    return wanted;
  }
}
