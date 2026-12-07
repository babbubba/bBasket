import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { IonIcon } from '@ionic/angular';
import { cameraOutline, chevronBackOutline, chevronForwardOutline, receiptOutline } from 'ionicons/icons';
import { Session } from './auth/session';
import { apiRequest } from './api/client';
import { createManualReceipt, getSpendingSummary, listReceipts } from './api/generated/sdk.gen';
import type {
  ReceiptDraftInput, ReceiptListItem, ReceiptMutationResponse, SpendingCurrencyView,
} from './api/generated/types.gen';
import { price } from './prices/price-display';
import { ApiClient } from './shared/api-client';
import { explain } from './receipts/receipt-problems';
import { ReceiptCapture } from './receipts/receipt-capture';
import { ReceiptDetail } from './receipts/receipt-detail';
import { EmptyState } from './shared/ui/empty-state';
import { PageHeader } from './shared/ui/page-header';
import { StatusBadge } from './shared/ui/status-badge';

type View = 'overview' | 'receipts' | 'capture' | 'detail';
type DateRange = { from: string; to: string };
type SpendingMonth = DateRange & { currencies: Pick<SpendingCurrencyView, 'currency' | 'totals'>[] };

function purchaseDay(day: Date): string {
  const month = String(day.getMonth() + 1).padStart(2, '0');
  const date = String(day.getDate()).padStart(2, '0');
  return `${day.getFullYear()}-${month}-${date}`;
}

@Component({
  selector: 'basket-home',
  imports: [DatePipe, NgTemplateOutlet, IonIcon, RouterLink, ReceiptCapture, ReceiptDetail, EmptyState, PageHeader, StatusBadge],
  providers: [ApiClient],
  templateUrl: './home.html',
  styleUrl: './home.css',
})
export class Home {
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly client = inject(ApiClient);
  private readonly route = inject(ActivatedRoute);
  private readScope?: AbortController;
  protected readonly query = toSignal(this.route.queryParamMap, { requireSync: true });
  protected readonly active = this.session.principal;
  protected readonly workspace = computed(() => this.active()?.workspaceId ?? null);
  protected readonly view = computed<View>(() => {
    const query = this.query();
    if (query.get('scontrino')) return 'detail';
    const view = query.get('vista');
    return view === 'acquisisci' ? 'capture' : view === 'scontrini' ? 'receipts' : 'overview';
  });
  protected readonly receipts = signal<ReceiptListItem[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly receiptsBusy = signal(false);
  protected readonly receiptsError = signal('');
  protected readonly manualBusy = signal(false);
  protected readonly manualError = signal('');
  protected readonly summary = signal<{ current: SpendingMonth; previous: SpendingMonth | null } | null>(null);
  protected readonly summaryBusy = signal(false);
  protected readonly summaryError = signal('');
  protected readonly confirmedCount = computed(() => this.summary()?.current.currencies
    .reduce((count, row) => count + Number(row.totals.receiptCount), 0) ?? 0);
  protected readonly trend = computed(() => {
    const summary = this.summary();
    if (!summary?.previous) return [];
    const current = new Map(summary.current.currencies.map(row => [row.currency, row.totals.declaredDue]));
    const previous = new Map(summary.previous.currencies.map(row => [row.currency, row.totals.declaredDue]));
    return [...new Set([...current.keys(), ...previous.keys()])].sort().map(currency => {
      const month = current.get(currency) ?? '0.00';
      const lastMonth = previous.get(currency) ?? '0.00';
      const scale = Math.max(Math.abs(Number(month)), Math.abs(Number(lastMonth)));
      return {
        currency, month, lastMonth,
        monthWidth: scale ? Math.abs(Number(month)) / scale * 100 : 0,
        lastMonthWidth: scale ? Math.abs(Number(lastMonth)) / scale * 100 : 0,
      };
    });
  });
  protected readonly price = price;
  protected readonly icons = { cameraOutline, chevronBackOutline, chevronForwardOutline, receiptOutline };

  constructor() {
    effect(onCleanup => {
      const workspace = this.workspace();
      const view = this.view();
      if (!workspace || view === 'detail' || view === 'capture') return;

      const scope = new AbortController();
      this.readScope = scope;
      onCleanup(() => {
        scope.abort();
        this.readScope = undefined;
      });

      untracked(() => {
        this.receipts.set([]);
        this.next.set(null);
        this.receiptsBusy.set(false);
        this.manualError.set('');
        void this.loadReceipts();
        if (view === 'overview') {
          this.summary.set(null);
          this.summaryBusy.set(false);
          void this.loadSpending();
        }
      });
    });
  }

  protected async loadReceipts(append = false): Promise<void> {
    const signal = this.readScope?.signal;
    const cursor = append ? this.next() : null;
    if (!signal || this.receiptsBusy() || (append && !cursor)) return;
    this.receiptsBusy.set(true);
    this.receiptsError.set('');
    try {
      const limit = this.view() === 'overview' ? 5 : 20;
      const { data } = await this.client.read(listReceipts({ ...apiRequest(signal), query: { limit, cursor: cursor ?? undefined } }));
      if (signal.aborted) return;
      this.receipts.update(items => append ? [...items, ...data.items] : data.items);
      this.next.set(data.nextCursor);
    } catch (error) {
      if (!signal.aborted) this.receiptsError.set(explain(error));
    } finally {
      if (!signal.aborted) this.receiptsBusy.set(false);
    }
  }

  protected async loadSpending(): Promise<void> {
    const signal = this.readScope?.signal;
    if (!signal || this.summaryBusy()) return;
    this.summaryBusy.set(true);
    this.summaryError.set('');
    const today = new Date();
    const year = today.getFullYear();
    const month = today.getMonth();
    const currentRange = { from: purchaseDay(new Date(year, month, 1)), to: purchaseDay(today) };
    const previousRange = { from: purchaseDay(new Date(year, month - 1, 1)), to: purchaseDay(new Date(year, month, 0)) };
    const [current, previous] = await Promise.allSettled([
      this.spendingMonth(currentRange, signal), this.spendingMonth(previousRange, signal),
    ]);
    if (signal.aborted) return;
    if (current.status === 'fulfilled') {
      this.summary.set({ current: current.value, previous: previous.status === 'fulfilled' ? previous.value : null });
    } else {
      this.summary.set(null);
      this.summaryError.set(explain(current.reason));
    }
    this.summaryBusy.set(false);
  }

  private async spendingMonth(range: DateRange, signal: AbortSignal): Promise<SpendingMonth> {
    const { data } = await this.client.read(getSpendingSummary({ ...apiRequest(signal), query: range }));
    return { ...range, currencies: data.currencies.map(({ currency, totals }) => ({ currency, totals })) };
  }

  protected receiptStatus(receipt: ReceiptListItem): { label: string; tone: 'neutral' | 'warning' | 'success' | 'error' } {
    if (receipt.status === 'Voided') return { label: 'Annullato', tone: 'neutral' };
    if (receipt.workingDraftId && receipt.workingDraftStatus === 'Failed') return { label: 'Estrazione non riuscita', tone: 'error' };
    if (receipt.workingDraftId) {
      return { label: receipt.publishedRevisionId ? 'Rettifica in bozza' : 'Bozza', tone: 'warning' };
    }
    return receipt.publishedRevisionId ? { label: 'Confermato', tone: 'success' } : { label: 'Senza bozza', tone: 'neutral' };
  }

  protected async manual(): Promise<void> {
    const workspace = this.workspace();
    const view = this.view();
    if (!workspace || this.manualBusy()) return;
    this.manualBusy.set(true);
    this.manualError.set('');
    try {
      const body: ReceiptDraftInput = { header: null, lines: null };
      const { data } = await this.client.mutate('manual', undefined,
        headers => createManualReceipt({ ...this.client.options(), headers, body }));
      if (this.workspace() === workspace && this.view() === view) await this.open(data);
    } catch (error) {
      if (this.workspace() === workspace && this.view() === view) this.manualError.set(explain(error));
    } finally {
      this.manualBusy.set(false);
    }
  }

  protected async startCapture(): Promise<void> {
    await this.router.navigate([], { relativeTo: this.route, queryParams: { vista: 'acquisisci' } });
  }

  protected async open(receipt: ReceiptMutationResponse): Promise<void> {
    await this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { scontrino: receipt.receiptId, job: receipt.jobId },
      replaceUrl: this.view() === 'capture',
    });
  }

  protected async back(): Promise<void> {
    await this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { vista: 'scontrini' },
      replaceUrl: this.view() === 'capture',
    });
  }
}
