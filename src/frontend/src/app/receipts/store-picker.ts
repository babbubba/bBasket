import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { IonButton } from '@ionic/angular';
import { getRetailChain, listRetailChains, listStores } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { explainProblem } from '../shared/problems';
import { ReceiptClient } from './receipt-client';
import { describeStore } from './store-text';

const pageSize = 100;

/** Cerca un punto vendita verificato: prima l'insegna (per testo), poi i suoi punti vendita filtrati per testo. */
@Component({
  selector: 'bb-store-picker',
  imports: [IonButton],
  templateUrl: './store-picker.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class StorePicker {
  private readonly client = inject(ReceiptClient);
  readonly chainId = input<string | null>(null);
  readonly hint = input('');
  readonly disabled = input(false);
  readonly actionLabel = input('Usa questo');
  readonly picked = output<StoreView>();

  protected readonly chain = signal<RetailChainView | null>(null);
  protected readonly chainText = signal('');
  protected readonly chains = signal<RetailChainView[] | null>(null);
  protected readonly stores = signal<StoreView[]>([]);
  protected readonly storeText = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly describe = describeStore;
  protected readonly truncated = computed(() => this.stores().length >= pageSize);
  protected readonly shown = computed(() => {
    const words = this.storeText().toLowerCase().split(/\s+/).filter(Boolean);
    return this.stores().filter(store => {
      const haystack = [store.address, store.city, store.postalCode, store.storeCode].filter(Boolean).join(' ').toLowerCase();
      return words.every(word => haystack.includes(word));
    });
  });

  constructor() {
    effect(() => {
      const id = this.chainId();
      this.chainText.set(this.hint());
      untracked(() => { if (id) void this.openChain(id); });
    });
  }

  protected async searchChains(): Promise<void> {
    const q = this.chainText().trim();
    if (q.length < 2 || this.busy()) return;
    await this.run(async () => {
      this.chains.set((await this.client.read(listRetailChains({ ...this.client.options(), query: { q, limit: 20 } }))).data);
    });
  }

  protected async chooseChain(chain: RetailChainView): Promise<void> {
    this.chain.set(chain);
    await this.loadStores(chain.id);
  }

  protected changeChain(): void {
    this.chain.set(null);
    this.stores.set([]);
    this.storeText.set('');
    this.error.set('');
  }

  private async openChain(id: string): Promise<void> {
    await this.run(async () => {
      const [chain, stores] = await Promise.all([
        this.client.read(getRetailChain({ ...this.client.options(), path: { id } })),
        this.client.read(listStores({ ...this.client.options(), query: { chainId: id, limit: pageSize } })),
      ]);
      this.chain.set(chain.data);
      this.stores.set(stores.data);
    });
  }

  private async loadStores(chainId: string): Promise<void> {
    await this.run(async () => {
      this.stores.set((await this.client.read(listStores({ ...this.client.options(), query: { chainId, limit: pageSize } }))).data);
    });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try { await work(); }
    catch (error) { this.error.set(explainProblem(error)); }
    finally { this.busy.set(false); }
  }
}
