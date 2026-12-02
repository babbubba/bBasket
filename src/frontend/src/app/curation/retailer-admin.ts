import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { addRetailChainAlias, getRetailChain, getStore, listRetailChains, listStores, removeRetailChainAlias, updateStore } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { describeStore } from '../receipts/store-text';
import { explainProblem } from '../shared/problems';

interface Versioned<T> { data: T; etag: string; }

const pageSize = 100;

/** Gestione curatore delle insegne (alias) e dei punti vendita (modifica con If-Match): ogni scrittura è auditata dal server. */
@Component({
  selector: 'bb-retailer-admin',
  providers: [ReceiptClient],
  templateUrl: './retailer-admin.html',
  styleUrls: ['../catalog/catalog-ui.css'],
})
export class RetailerAdmin {
  private readonly session = inject(Session);
  private readonly client = inject(ReceiptClient);
  protected readonly query = signal('');
  protected readonly chains = signal<RetailChainView[]>([]);
  protected readonly chain = signal<Versioned<RetailChainView> | null>(null);
  protected readonly stores = signal<StoreView[]>([]);
  protected readonly storeFilter = signal('');
  protected readonly editing = signal<Versioned<StoreView> | null>(null);
  protected readonly alias = signal('');
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly describe = describeStore;
  protected readonly shown = computed(() => {
    const words = this.storeFilter().toLowerCase().split(/\s+/).filter(Boolean);
    return this.stores().filter(store => words.every(word => [store.address, store.city, store.postalCode, store.storeCode]
      .filter(Boolean).join(' ').toLowerCase().includes(word)));
  });

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.search());
    });
  }

  protected search(): Promise<void> {
    return this.run(async () => {
      const q = this.query().trim();
      this.chains.set((await this.client.read(listRetailChains({ ...this.client.options(), query: { q: q || undefined, limit: 50 } }))).data);
    });
  }

  protected openChain(id: string): Promise<void> {
    return this.run(async () => this.loadChain(id));
  }

  private async loadChain(id: string): Promise<void> {
    const [chain, stores] = await Promise.all([
      this.client.read(getRetailChain({ ...this.client.options(), path: { id } })),
      this.client.read(listStores({ ...this.client.options(), query: { chainId: id, limit: pageSize } })),
    ]);
    this.chain.set({ data: chain.data, etag: chain.etag });
    this.stores.set(stores.data);
    this.editing.set(null);
    this.storeFilter.set('');
    this.alias.set('');
  }

  protected closeChain(): void {
    this.chain.set(null);
    this.editing.set(null);
  }

  protected addAlias(): Promise<void> {
    const chain = this.chain();
    const alias = this.alias().trim();
    if (!chain || !alias) return Promise.resolve();
    return this.run(async () => {
      const result = await this.client.versioned(['alias-add', chain.data.id, chain.etag, alias], chain.etag, headers => addRetailChainAlias({
        ...this.client.options(), headers, path: { id: chain.data.id }, body: { alias } }));
      this.chain.set({ data: result.data, etag: result.etag });
      this.alias.set('');
      this.notice.set('Alias aggiunto.');
    });
  }

  protected removeAlias(alias: string): Promise<void> {
    const chain = this.chain();
    if (!chain) return Promise.resolve();
    return this.run(async () => {
      const result = await this.client.versioned(['alias-remove', chain.data.id, chain.etag, alias], chain.etag, headers => removeRetailChainAlias({
        ...this.client.options(), headers, path: { id: chain.data.id }, query: { alias } }));
      this.chain.set({ data: result.data, etag: result.etag });
      this.notice.set('Alias rimosso.');
    });
  }

  protected editStore(id: string): Promise<void> {
    return this.run(async () => {
      const store = await this.client.read(getStore({ ...this.client.options(), path: { id } }));
      this.editing.set({ data: store.data, etag: store.etag });
    });
  }

  protected saveStore(event: Event): Promise<void> {
    event.preventDefault();
    const current = this.editing();
    if (!current) return Promise.resolve();
    const form = new FormData(event.target as HTMLFormElement);
    const text = (name: string) => String(form.get(name) ?? '').trim() || null;
    const body = { legalEntityId: current.data.legalEntityId, storeCode: text('storeCode'), address: text('address'), city: text('city'),
      postalCode: text('postalCode'), timeZone: text('timeZone') };
    return this.run(async () => {
      const result = await this.client.versioned(['store-edit', current.data.id, current.etag, body], current.etag, headers => updateStore({
        ...this.client.options(), headers, path: { id: current.data.id }, body }));
      this.stores.update(rows => rows.map(row => row.id === result.data.id ? result.data : row));
      this.editing.set(null);
      this.notice.set('Punto vendita aggiornato. I prezzi e il riconoscimento useranno i nuovi dati.');
    });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    try { await work(); }
    catch (error) { this.feedback.set(explainProblem(error)); }
    finally { this.busy.set(false); }
  }
}
