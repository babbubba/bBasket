import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router } from '@angular/router';
import { distinctUntilChanged, map } from 'rxjs';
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
import { latestRequest, withTicket } from '../shared/latest-request';
import { day, price, storeLabel } from './price-display';
import {
  applyQuery, currencyParam, dayParam, formValue, idParam, invertedPeriod, invertedPeriodMessage, sameQuery,
} from './query-filters';
import { SpendingReceipts } from './spending-receipts';

type SpendingReceiptFilters = NonNullable<ListSpendingReceiptsData['query']>;

/** Filtri applicati, letti dall'indirizzo (`dal`, `al`, `valuta`, `insegna`, `negozio`). */
interface SpendingQuery {
  from?: string;
  to?: string;
  currency: string;
  chain: string;
  store: string;
}

function readQuery(params: ParamMap): SpendingQuery {
  const chain = idParam(params, 'insegna') ?? '';
  return {
    from: dayParam(params, 'dal'), to: dayParam(params, 'al'), currency: currencyParam(params) ?? 'EUR',
    chain, store: chain ? idParam(params, 'negozio') ?? '' : '',
  };
}

@Component({
  imports: [EmptyState, PageHeader, StatusBadge, SpendingReceipts],
  providers: [ReceiptClient],
  templateUrl: './spending.html',
  styleUrl: './prices.css',
})
export class Spending {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly requests = latestRequest();
  private readonly rows = signal<SpendingCurrencyView[]>([]);
  protected readonly applied = toSignal(this.route.queryParamMap.pipe(map(readQuery), distinctUntilChanged(sameQuery)),
    { requireSync: true });
  /** Il riepilogo dipende solo dal periodo: valuta, insegna e punto vendita si scelgono sui dati già caricati. */
  private readonly period = computed(() => ({ from: this.applied().from, to: this.applied().to }), { equal: sameQuery });
  protected readonly currency = computed(() => this.applied().currency);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly feedback = signal('');
  protected readonly sessionActive = computed(() => !!this.session.principal()?.workspaceId);
  protected readonly availableCurrencies = computed(() => [...new Set(['EUR', this.currency(), ...this.rows().map(row => row.currency)])].sort());
  protected readonly current = computed(() => this.rows().find(row => row.currency === this.currency()));
  /** Insegna e punto vendita dell'indirizzo, solo se esistono nei dati del periodo e della valuta. */
  protected readonly chain = computed(() => this.current()?.chains.find(row => (row.chainId ?? 'unknown') === this.applied().chain));
  protected readonly store = computed(() => this.chain()?.stores.find(row => row.storeId === this.applied().store));
  protected readonly chosenChain = computed(() => this.chain() ? this.applied().chain : '');
  protected readonly chosenStore = computed(() => this.store() ? this.applied().store : '');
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
  protected readonly day = day;
  protected readonly storeLabel = storeLabel;

  constructor() {
    effect(() => {
      const period = this.period();
      const owner = this.session.principal()?.workspaceId;
      untracked(() => this.reload(period, owner));
    });
    // Un elenco di scontrini aperto appartiene ai filtri con cui è stato aperto: cambiando filtri si chiude.
    effect(() => {
      this.applied();
      untracked(() => this.openGroup.set(null));
    });
  }

  protected async load(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (!(event.target instanceof HTMLFormElement)) return;
    const form = new FormData(event.target);
    const from = formValue(form, 'from');
    const to = formValue(form, 'to');
    if (invertedPeriod(from ?? undefined, to ?? undefined)) {
      this.feedback.set(invertedPeriodMessage);
      return;
    }
    await this.navigate({ dal: from, al: to });
  }

  protected async changeCurrency(value: string): Promise<void> {
    await this.navigate({ valuta: value || null, insegna: null, negozio: null });
  }

  protected async changeChain(value: string): Promise<void> {
    await this.navigate({ insegna: value || null, negozio: null });
  }

  protected async changeStore(value: string): Promise<void> {
    await this.navigate({ negozio: value || null });
  }

  protected retry(): void {
    this.reload(this.period(), this.session.principal()?.workspaceId);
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

  /**
   * Chiave della riga coerente con il filtro di drill-down: un gruppo stampato può avere anche `storeId` (punto vendita non più
   * verificato), quindi si usa l'id del negozio solo per i gruppi verificati e la chiave opaca `printedKey` per quelli stampati.
   */
  protected rowKey(row: SpendingStoreView): string {
    if (row.identity === 'Verified' && row.storeId) return 'v:' + row.storeId;
    if (row.identity === 'PrintedUnverified' && row.printedKey) return 'p:' + row.printedKey;
    return 'unknown-group';
  }

  private navigate(params: Record<string, string | null>): Promise<void> {
    return applyQuery(this.router, this.route, params, () => this.retry());
  }

  /** Nuovo periodo: annulla il caricamento in volo e riparte con il periodo più recente. */
  private reload(period: { from?: string; to?: string }, owner: string | null | undefined): void {
    this.feedback.set('');
    if (!owner) {
      this.requests.cancel();
      this.rows.set([]);
      this.loaded.set(false);
      this.busy.set(false);
      return;
    }
    if (invertedPeriod(period.from, period.to)) {
      this.requests.cancel();
      this.rows.set([]);
      this.loaded.set(false);
      this.busy.set(false);
      this.feedback.set(invertedPeriodMessage);
      return;
    }
    void this.fetch(period);
  }

  private async fetch(period: { from?: string; to?: string }): Promise<void> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    try {
      const { data } = await this.client.read(getSpendingSummary({
        ...withTicket(this.client.options(), ticket), query: { from: period.from, to: period.to },
      }));
      if (!ticket.current()) return;
      this.rows.set(data.currencies);
      this.loaded.set(true);
      this.openGroup.set(null);
    } catch (error) {
      if (!ticket.current()) return;
      this.rows.set([]);
      this.loaded.set(false);
      this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
  }
}
