import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, effect, inject, signal, untracked } from '@angular/core';
import { getSpendingSummary } from '../api/generated/sdk.gen';
import type { SpendingCurrencyView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { price, storeLabel } from './price-display';

@Component({
  imports: [DatePipe, EmptyState, PageHeader],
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
      if (this.chosenChain() && !this.chain()) this.changeChain('');
      if (this.chosenStore() && !this.store()) this.chosenStore.set('');
    } catch (error) {
      if (!this.destroy.destroyed && this.session.principal()?.workspaceId === owner) this.feedback.set(explainProblem(error));
    } finally { this.busy.set(false); }
  }
}
