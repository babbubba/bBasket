import { inject, Injectable, signal } from '@angular/core';
import { getRetailChain, getRetailerLegalEntity, getStore } from '../api/generated/sdk.gen';
import type { RetailChainView, RetailerLegalEntityView, StoreView } from '../api/generated/types.gen';
import { ApiClient } from './api-client';
import { describeChainStore } from './store-text';

/**
 * Cache per componente di insegne e punti vendita globali, così gli elenchi mostrano nomi e non identificatori.
 * Solo le letture riuscite restano in cache: un errore viene mostrato come «non disponibile» ma la richiesta successiva
 * dello stesso id riprova.
 */
@Injectable()
export class RetailerDirectory {
  private readonly client = inject(ApiClient);
  private readonly pending = new Set<string>();
  readonly chains = signal<ReadonlyMap<string, RetailChainView>>(new Map());
  readonly stores = signal<ReadonlyMap<string, StoreView>>(new Map());
  readonly legalEntities = signal<ReadonlyMap<string, RetailerLegalEntityView>>(new Map());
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

  async ensureLegalEntities(ids: Iterable<string | null | undefined>): Promise<void> {
    const loaded = await this.load(this.fresh(ids, this.legalEntities()), id => getRetailerLegalEntity({ ...this.client.options(), path: { id } }));
    if (loaded.length) this.legalEntities.update(current => new Map([...current, ...loaded.map(legal => [legal.id, legal] as const)]));
  }

  /**
   * Punto vendita già letto altrove (per esempio scelto nel selettore): entra in cache e la sua insegna viene caricata, così
   * {@link storeLabel} passa da «Caricamento…» al nome (o a «Insegna non disponibile» se la lettura fallisce).
   */
  async remember(store: StoreView): Promise<void> {
    this.stores.update(current => new Map(current).set(store.id, store));
    this.forget([store.id]);
    await this.ensureChains([store.chainId]);
  }

  chainName(id: string | null | undefined): string {
    if (!id) return '';
    const chain = this.chains().get(id);
    if (chain) return chain.canonicalName;
    return this.failed().has(id) ? 'Insegna non disponibile' : 'Caricamento…';
  }

  legalName(id: string | null | undefined): string {
    if (!id) return '';
    const legal = this.legalEntities().get(id);
    if (legal) return legal.vatNumber ? `${legal.legalName} · P. IVA ${legal.vatNumber}` : legal.legalName;
    return this.failed().has(id) ? 'Società non disponibile' : 'Caricamento…';
  }

  /** «Insegna · indirizzo, città (codice)» oppure un segnaposto finché il record non è stato letto. */
  storeLabel(id: string | null | undefined): string {
    if (!id) return '';
    const store = this.stores().get(id);
    if (store) return describeChainStore(this.chainName(store.chainId), store);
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
