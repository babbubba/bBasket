import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, effect, inject, signal, untracked } from '@angular/core';
import { getSpendingSummary } from '../api/generated/sdk.gen';
import type {
  ListSpendingReceiptsData, SpendingChainView, SpendingCurrencyView, SpendingStoreView,
} from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { price, storeLabel } from './price-display';
import { SpendingReceipts } from './spending-receipts';

type SpendingReceiptFilters = NonNullable<ListSpendingReceiptsData['query']>;

@Component({
  imports: [DatePipe, EmptyState, PageHeader, StatusBadge, SpendingReceipts],
  providers: [ReceiptClient],
  templateUrl: './spending.html',
  styleUrl: './prices.css',
})
export class Spending {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private readonly destroy = inject(DestroyRef);
  private readonly rows = signal<SpendingCurrencyView[]>([]);
  protected readonly currency = signal('EUR');
  protected readonly chosenChain = signal('');
  protected readonly chosenStore = signal('');
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly period = signal<{ from?: string; to?: string }>({});
  protected readonly sessionActive = computed(() => !!this.session.principal()?.workspaceId);
  protected readonly availableCurrencies = computed(() => [...new Set(['EUR', this.currency(), ...this.rows().map(row => row.currency)])].sort());
  protected readonly current = computed(() => this.rows().find(row => row.currency === this.currency()));
  protected readonly chain = computed(() => this.current()?.chains.find(row => (row.chainId ?? 'unknown') === this.chosenChain()));
  protected readonly store = computed(() => this.chain()?.stores.find(row => row.storeId === this.chosenStore()));
  protected readonly totals = computed(() => this.store()?.totals ?? this.chain()?.totals ?? this.current()?.totals);
  protected readonly spendingGroups = computed(() => {
    const chain = this.chain();
    return chain ? [chain] : this.current()?.chains ?? [];
  });
  protected readonly openGroup = signal<{ key: string; filters: SpendingReceiptFilters } | null>(null);
  /** Scontrini del punto vendita verificato scelto nel filtro, con gli stessi from/to/currency del riepilogo. */
  protected readonly storeReceipts = computed<SpendingReceiptFilters | null>(() => {
    const store = this.store();
    return store?.storeId ? { ...this.base(), storeId: store.storeId } : null;
  });
  protected readonly price = price;
  protected readonly storeLabel = storeLabel;

  constructor() {
    effect(() => {
      const owner = this.session.principal()?.workspaceId;
      untracked(() => {
        this.rows.set([]);
        if (owner) void this.load();
      });
    });
  }

  protected changeCurrency(value: string): void {
    this.currency.set(value);
    this.changeChain('');
  }

  protected changeChain(value: string): void {
    this.chosenChain.set(value);
    this.chosenStore.set('');
    this.openGroup.set(null);
  }

  private base(): SpendingReceiptFilters {
    const { from, to } = this.period();
    return { from, to, currency: this.currency() };
  }

  /** Il nome di un gruppo di insegna: il testo stampato non è mai presentato come identità certa. */
  protected chainName(group: SpendingChainView): string {
    return group.identity === 'Verified' ? group.chainName ?? 'Insegna' : 'Punti vendita non verificati';
  }

  protected storeRow(row: SpendingStoreView): { title: string; detail: string; kind: 'verified' | 'printed' | 'unknown' } {
    if (row.identity === 'Verified') return { title: storeLabel(row), detail: '', kind: 'verified' };
    if (row.identity === 'PrintedUnverified') {
      return { title: row.printedName ?? 'Nome non stampato', detail: row.printedAddress ?? 'Indirizzo non stampato', kind: 'printed' };
    }
    return { title: 'Punto vendita ignoto', detail: 'Nessun nome o indirizzo stampato sullo scontrino', kind: 'unknown' };
  }

  protected toggleGroup(key: string, filters: SpendingReceiptFilters): void {
    this.openGroup.update(current => current?.key === key ? null : { key, filters: { ...this.base(), ...filters } });
  }

  protected groupFilters(group: SpendingChainView): SpendingReceiptFilters {
    return group.identity === 'Verified' && group.chainId ? { chainId: group.chainId } : { unknownStore: true };
  }

  protected rowFilters(row: SpendingStoreView): SpendingReceiptFilters {
    if (row.identity === 'Verified' && row.storeId) return { storeId: row.storeId };
    if (row.identity === 'PrintedUnverified' && row.printedKey) return { printedGroup: row.printedKey };
    return { unknownGroup: true };
  }

  protected rowKey(row: SpendingStoreView): string {
    return row.storeId ?? row.printedKey ?? 'unknown-group';
  }

  protected async load(event?: SubmitEvent): Promise<void> {
    event?.preventDefault();
    const owner = this.session.principal()?.workspaceId;
    if (!owner || this.busy()) return;
    const form = event ? new FormData(event.target as HTMLFormElement) : null;
    const from = String(form?.get('from') ?? '') || undefined;
    const to = String(form?.get('to') ?? '') || undefined;
    this.feedback.set('');
    if (from && to && from > to) {
      this.feedback.set('La data finale deve coincidere o seguire quella iniziale.');
      return;
    }
    this.busy.set(true);
    try {
      const { data } = await this.client.read(getSpendingSummary({ ...this.client.options(), query: { from, to } }));
      if (this.destroy.destroyed || this.session.principal()?.workspaceId !== owner) return;
      this.rows.set(data.currencies);
      this.period.set({ from, to });
      this.openGroup.set(null);
      if (this.chosenChain() && !this.chain()) this.changeChain('');
      if (this.chosenStore() && !this.store()) this.chosenStore.set('');
    } catch (error) {
      if (!this.destroy.destroyed && this.session.principal()?.workspaceId === owner) this.feedback.set(explainProblem(error));
    } finally { this.busy.set(false); }
  }
}
