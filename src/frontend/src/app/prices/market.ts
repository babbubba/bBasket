import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { listMarketPrices, listPriceSources } from '../api/generated/sdk.gen';
import type { ListMarketPricesData, MarketPricesView, MarketPriceView, PriceSourcesSummaryView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { StatusBadge } from '../shared/ui/status-badge';
import { basisUnit, decimal, historicFormat, price } from './price-display';
import { marketSeries } from './price-series';
import { PriceTrend } from './price-trend';
import { explainPriceProblem, promotionLabels, sourceReasonLabel } from './price-text';
import { ProductChoice, ProductSearch } from './product-search';
import { RetailerFilter } from './retailer-filter';

type MarketFilters = NonNullable<ListMarketPricesData['query']>;
const comparisonReasons: Record<string, string> = {
  'Incompatible basis': 'Scegli una sola base di confronto.',
  'Incompatible currency': 'Scegli una sola valuta.',
  'Different merchandise': 'Le osservazioni si riferiscono a prodotti non confrontabili.',
  'Pack prices comparable only for the same format': 'Per confrontare i prezzi a confezione serve lo stesso formato verificato.',
  'Promotion kind outside the comparison policy': 'Scegli una sola condizione di promozione.',
};

/** «Mercato condiviso»: osservazioni pubblicate da tutti, solo per prodotti verificati; mai righe o scontrini privati. */
@Component({
  selector: 'bb-market-prices',
  imports: [DatePipe, NgTemplateOutlet, RouterLink, EmptyState, StatusBadge, PriceTrend, ProductSearch, RetailerFilter],
  providers: [ReceiptClient],
  templateUrl: './market.html',
  styleUrl: './prices.css',
})
export class Market {
  private readonly client = inject(ReceiptClient);
  private readonly applied = signal<MarketFilters | null>(null);
  protected readonly choice = signal<ProductChoice | null>(null);
  protected readonly chain = signal('');
  protected readonly store = signal('');
  protected readonly results = signal<MarketPricesView | null>(null);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly sources = signal<PriceSourcesSummaryView | null>(null);
  protected readonly sourcesFailed = signal(false);
  protected readonly price = price;
  protected readonly decimal = decimal;
  protected readonly basisUnit = basisUnit;
  protected readonly promotions = promotionLabels;
  protected readonly series = computed(() => marketSeries(this.results()?.items ?? []));
  protected readonly sortingByPrice = () => this.applied()?.order === 'price';
  protected readonly comparingFormat = () => this.applied()?.formatId;
  /** Filtri che restringono davvero il risultato: l'ordinaria condizione di default conta, perché esclude le promozioni. */
  protected readonly restrictive = computed(() => {
    const filters = this.applied();
    if (!filters) return [];
    const rows: string[] = [];
    if (filters.from || filters.to) rows.push('il periodo');
    if (filters.chainId || filters.storeId) rows.push('l’insegna o il punto vendita');
    if (filters.basis || filters.quality) rows.push('la base o la qualità del dato');
    if (filters.formatId) rows.push('il formato');
    if (filters.promo !== 'Any') rows.push('la condizione di promozione');
    return rows;
  });
  protected readonly ownSources = computed(() => {
    const summary = this.sources();
    if (!summary) return null;
    const count = (status: string) => Number(summary.byStatus.find(row => row.status === status)?.count ?? 0);
    const waiting = Number(summary.total) - count('Published');
    const main = [...summary.byReason].filter(row => row.status !== 'Published')
      .sort((a, b) => Number(b.count) - Number(a.count))[0];
    return { total: Number(summary.total), published: count('Published'), waiting, sharing: summary.sharingEnabled,
      main: main ? sourceReasonLabel(main.reason, main.status) : '' };
  });

  protected pick(choice: ProductChoice | null): void {
    this.choice.set(choice);
    this.results.set(null);
    this.applied.set(null);
    this.feedback.set('');
  }

  protected async searchPrices(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const choice = this.choice();
    if (!choice || this.busy()) return;
    const form = new FormData(event.target as HTMLFormElement);
    const from = this.formText(form, 'from');
    const to = this.formText(form, 'to');
    if (from && to && from > to) {
      this.feedback.set('La data finale deve coincidere o seguire quella iniziale.');
      return;
    }
    const scope = choice.kind === 'family' ? { merchandiseProductId: choice.id } : { productId: choice.id };
    await this.loadPrices({ ...scope, from, to, chainId: this.chain() || undefined, storeId: this.store() || undefined,
      currency: this.formText(form, 'currency')?.toUpperCase(), basis: this.formText(form, 'basis'),
      quality: this.formText(form, 'quality'), promo: this.formText(form, 'promo'), order: 'date', limit: 25 });
  }

  protected async sort(): Promise<void> {
    const filters = this.applied();
    if (filters && this.results()?.comparison.comparable)
      await this.loadPrices({ ...filters, order: this.sortingByPrice() ? 'date' : 'price' });
  }

  protected async more(): Promise<void> {
    const filters = this.applied();
    const cursor = this.results()?.nextCursor;
    if (filters && cursor) await this.loadPrices(filters, cursor);
  }

  protected async compareFormat(formatId?: string): Promise<void> {
    const filters = this.applied();
    if (filters) await this.loadPrices({ ...filters, formatId, order: 'date' });
  }

  protected reason(reason: string | null): string {
    return (reason && comparisonReasons[reason]) || 'Le osservazioni disponibili hanno condizioni di confronto diverse.';
  }

  protected format(row: MarketPriceView): string {
    return historicFormat(row.formatNetQuantity, row.formatNetUnit, row.formatDrainedQuantity,
      row.formatDrainedUnit, row.formatPackCount, row.formatQuantityPerPiece, row.formatPerPieceUnit);
  }

  private async loadPrices(filters: MarketFilters, cursor?: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listMarketPrices({ ...this.client.options(), query: { ...filters, cursor } }));
      if (cursor) data.items = [...(this.results()?.items ?? []), ...data.items];
      this.results.set(data);
      this.applied.set(filters);
      if (!data.items.length) void this.loadSources();
    } catch (error) {
      this.feedback.set(explainPriceProblem(error));
    } finally { this.busy.set(false); }
  }

  /** Diagnostica leggera per lo stato vuoto: solo il riepilogo delle proprie fonti, mai dati di altri. */
  private async loadSources(): Promise<void> {
    this.sourcesFailed.set(false);
    try {
      const { data } = await this.client.read(listPriceSources({ ...this.client.options(), query: { current: true, limit: 1 } }));
      this.sources.set(data.summary);
    } catch {
      this.sources.set(null);
      this.sourcesFailed.set(true);
    }
  }

  private formText(form: FormData, name: string): string | undefined {
    return String(form.get(name) ?? '').trim() || undefined;
  }
}
