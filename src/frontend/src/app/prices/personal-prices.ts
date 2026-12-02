import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { listPersonalPrices } from '../api/generated/sdk.gen';
import type { ListPersonalPricesData, PersonalFormatView, PersonalPriceView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { StatusBadge } from '../shared/ui/status-badge';
import { basisUnit, decimal, historicFormat, price } from './price-display';
import { personalSeries } from './price-series';
import { PriceTrend } from './price-trend';
import { comparableReasonLabels, explainPriceProblem, personalPromotionLabels, quantityOriginLabels } from './price-text';
import { ProductChoice, ProductSearch } from './product-search';
import { RetailerFilter } from './retailer-filter';

type Filters = NonNullable<ListPersonalPricesData['query']>;

const matches: Record<string, string> = {
  ProductName: 'Trovato nel nome del prodotto verificato',
  PrintedText: 'Trovato nel testo stampato: il prodotto non è identificato',
};

/** «I miei prezzi»: gli acquisti confermati del proprietario, consultabili senza consenso, negozio verificato o prodotto di catalogo. */
@Component({
  selector: 'bb-personal-prices',
  imports: [DatePipe, NgTemplateOutlet, RouterLink, EmptyState, StatusBadge, PriceTrend, ProductSearch, RetailerFilter],
  providers: [ReceiptClient],
  templateUrl: './personal-prices.html',
  styleUrl: './prices.css',
})
export class PersonalPrices {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private filters: Filters = { currency: 'EUR', limit: 25 };
  protected readonly principal = this.session.principal;
  protected readonly rows = signal<PersonalPriceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly feedback = signal('');
  protected readonly chain = signal('');
  protected readonly store = signal('');
  protected readonly product = signal<ProductChoice | null>(null);
  protected readonly series = computed(() => personalSeries(this.rows()));
  protected readonly decimal = decimal;
  protected readonly price = price;
  protected readonly basisUnit = basisUnit;
  protected readonly matches = matches;
  protected readonly promotions = personalPromotionLabels;
  protected readonly origins = quantityOriginLabels;
  protected readonly comparableReasons = comparableReasonLabels;

  constructor() {
    effect(() => {
      const owner = this.principal()?.workspaceId;
      untracked(() => {
        this.rows.set([]);
        this.next.set(null);
        this.loaded.set(false);
        if (owner) void this.load();
      });
    });
  }

  protected async search(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    const form = new FormData(event.target as HTMLFormElement);
    const text = (name: string) => String(form.get(name) ?? '').trim() || undefined;
    const from = text('from');
    const to = text('to');
    if (from && to && from > to) {
      this.feedback.set('La data finale deve coincidere o seguire quella iniziale.');
      return;
    }
    this.filters = {
      from, to, q: text('q'), currency: text('currency')?.toUpperCase() ?? 'EUR', limit: 25,
      identity: text('identity'), promo: text('promo'),
      chainId: this.chain() || undefined, storeId: this.store() || undefined, productId: this.product()?.id,
    };
    await this.load();
  }

  protected async load(append = false): Promise<void> {
    const owner = this.principal()?.workspaceId;
    if (!owner || this.busy()) return;
    const cursor = append ? this.next() ?? undefined : undefined;
    this.busy.set(true);
    this.feedback.set('');
    if (!append) {
      this.rows.set([]);
      this.next.set(null);
    }
    try {
      const { data } = await this.client.read(listPersonalPrices({ ...this.client.options(), query: { ...this.filters, cursor } }));
      if (this.principal()?.workspaceId !== owner) return;
      this.rows.update(current => [...current, ...data.items]);
      this.next.set(data.nextCursor);
      this.loaded.set(true);
    } catch (error) {
      if (this.principal()?.workspaceId === owner) this.feedback.set(explainPriceProblem(error));
    } finally { this.busy.set(false); }
  }

  protected format(row: PersonalFormatView): string {
    return historicFormat(row.netQuantity, row.netUnit, row.drainedQuantity, row.drainedUnit,
      row.packCount, row.perPieceQuantity, row.perPieceUnit);
  }

  protected identified(row: PersonalPriceView): boolean {
    return row.identity === 'Verified';
  }

  protected location(row: PersonalPriceView): string {
    const verified = [row.chain, row.storeAddress, row.storeCity].filter(Boolean).join(' · ');
    if (verified) return verified;
    return row.printedMerchant ? `${row.printedMerchant} (non verificato)` : 'Punto vendita ignoto';
  }

  /** Il prezzo unitario si mostra solo se confrontabile; il netto della riga è sempre mostrato. */
  protected showUnitPrices(row: PersonalPriceView): boolean {
    return row.comparable && row.quantityOrigin !== 'Unknown' && row.prices.length > 0;
  }

  protected shownPrinted(row: PersonalPriceView): string | null {
    const printed = row.printedDescription?.trim();
    if (!printed) return null;
    return this.identified(row) && printed.toLowerCase() === (row.name ?? '').toLowerCase() ? null : printed;
  }
}
