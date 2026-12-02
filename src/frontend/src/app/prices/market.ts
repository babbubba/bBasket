import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  listMarketPrices, listMerchandiseProducts, listRetailChains, listStores, searchCommercialProducts,
} from '../api/generated/sdk.gen';
import type {
  ListMarketPricesData, MarketPricesView, MarketPriceView, RetailChainView, StoreView,
} from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { basisUnit, decimal, historicFormat, price, storeLabel } from './price-display';

type MarketFilters = NonNullable<ListMarketPricesData['query']>;
type Choice = { id: string; name: string };
type Candidate = { id: string; label: string; hints: string[] };
const catalogStatuses: Record<string, string> = {
  Verified: 'verificato', Proposed: 'proposta', Conflicting: 'in conflitto', Rejected: 'rifiutato', Deprecated: 'obsoleto',
};
const promotions: Record<string, string> = {
  Regular: 'Prezzo ordinario', GeneralPromotion: 'Promozione generale', Personal: 'Prezzo ordinario, sconto personale escluso',
};
const comparisonReasons: Record<string, string> = {
  'Incompatible basis': 'Scegli una sola base di confronto.',
  'Incompatible currency': 'Scegli una sola valuta.',
  'Different merchandise': 'Le osservazioni si riferiscono a prodotti non confrontabili.',
  'Pack prices comparable only for the same format': 'Per confrontare i prezzi a confezione serve lo stesso formato verificato.',
  'Promotion kind outside the comparison policy': 'Scegli una sola condizione di promozione.',
};

@Component({
  imports: [DatePipe, NgTemplateOutlet, RouterLink, EmptyState, PageHeader, StatusBadge],
  providers: [ReceiptClient],
  templateUrl: './market.html',
  styleUrl: './prices.css',
})
export class Market {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private storeRequest = 0;
  private readonly applied = signal<MarketFilters | null>(null);
  protected readonly chains = signal<RetailChainView[]>([]);
  protected readonly stores = signal<StoreView[]>([]);
  protected readonly results = signal<MarketPricesView | null>(null);
  protected readonly productType = signal('merchandise');
  protected readonly choices = signal<Choice[]>([]);
  protected readonly selected = signal('');
  protected readonly selectedChain = signal('');
  protected readonly searched = signal(false);
  protected readonly lookingUp = signal(false);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly locationFeedback = signal('');
  protected readonly price = price;
  protected readonly decimal = decimal;
  protected readonly basisUnit = basisUnit;
  protected readonly storeLabel = storeLabel;
  protected readonly promotions = promotions;
  protected readonly sortingByPrice = () => this.applied()?.order === 'price';
  protected readonly comparingFormat = () => this.applied()?.formatId;

  constructor() {
    effect(() => {
      if (this.session.principal()?.workspaceId) untracked(() => void this.loadChains());
    });
  }

  protected changeProductType(type: string): void {
    this.productType.set(type);
    this.choices.set([]);
    this.searched.set(false);
    this.changeProduct('');
  }

  protected changeProduct(id: string): void {
    this.selected.set(id);
    this.results.set(null);
    this.feedback.set('');
  }

  /**
   * Due famiglie o due prodotti possono avere lo stesso nome canonico: senza un dettaglio
   * aggiuntivo le voci dell'elenco sarebbero indistinguibili e la scelta impossibile.
   * Il dettaglio è aggiunto solo alle etichette ambigue, usando il primo suggerimento
   * che distingue davvero le voci in conflitto e, in mancanza, un prefisso dell'id.
   */
  private disambiguate(candidates: Candidate[]): Choice[] {
    const groups = new Map<string, Candidate[]>();
    for (const candidate of candidates) {
      const group = groups.get(candidate.label) ?? [];
      group.push(candidate);
      groups.set(candidate.label, group);
    }
    return candidates.map(candidate => {
      const group = groups.get(candidate.label) ?? [];
      if (group.length < 2) return { id: candidate.id, name: candidate.label };
      for (let index = 0; index < candidate.hints.length; index += 1) {
        const values = group.map(item => item.hints[index] ?? '');
        if (values.every(Boolean) && new Set(values).size === group.length) {
          return { id: candidate.id, name: `${candidate.label} · ${candidate.hints[index]}` };
        }
      }
      return { id: candidate.id, name: `${candidate.label} · #${candidate.id.slice(0, 8)}` };
    });
  }

  protected async searchProducts(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (this.lookingUp() || this.busy()) return;
    const q = this.formText(new FormData(event.target as HTMLFormElement), 'q');
    if (!q) {
      this.feedback.set('Inserisci il nome da cercare.');
      return;
    }
    this.changeProduct('');
    this.choices.set([]);
    this.lookingUp.set(true);
    this.searched.set(false);
    try {
      const { data } = this.productType() === 'merchandise'
        ? await this.client.read(listMerchandiseProducts({ ...this.client.options(), query: { q, limit: 30 } }))
        : await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 30 } }));
      const candidates: Candidate[] = data.map(row => ({
        id: row.id,
        label: 'variant' in row && row.variant ? `${row.canonicalName} · ${row.variant}` : row.canonicalName,
        hints: 'preferredComparisonBasis' in row
          ? [`al ${basisUnit(row.preferredComparisonBasis)}`, catalogStatuses[row.status] ?? row.status]
          : [catalogStatuses[row.status] ?? row.status],
      }));
      const choices = this.disambiguate(candidates);
      this.choices.set(choices);
      this.changeProduct(choices.length === 1 ? choices[0]?.id ?? '' : '');
      this.searched.set(true);
    } catch (error) {
      this.feedback.set(explainProblem(error));
    } finally { this.lookingUp.set(false); }
  }

  protected async changeChain(chainId: string): Promise<void> {
    const version = ++this.storeRequest;
    this.selectedChain.set(chainId);
    this.stores.set([]);
    this.locationFeedback.set('');
    if (!chainId) return;
    try {
      const { data } = await this.client.read(listStores({ ...this.client.options(), query: { chainId, limit: 100 } }));
      if (version === this.storeRequest) this.stores.set(data);
    } catch (error) {
      if (version === this.storeRequest) this.locationFeedback.set(explainProblem(error));
    }
  }

  protected async searchPrices(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const id = this.selected();
    if (!id || this.busy()) return;
    const form = new FormData(event.target as HTMLFormElement);
    const from = this.formText(form, 'from');
    const to = this.formText(form, 'to');
    if (from && to && from > to) {
      this.feedback.set('La data finale deve coincidere o seguire quella iniziale.');
      return;
    }
    const scope = this.productType() === 'merchandise' ? { merchandiseProductId: id } : { productId: id };
    await this.loadPrices({ ...scope, from, to, chainId: this.selectedChain() || undefined, storeId: this.formText(form, 'store'),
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

  private async loadChains(): Promise<void> {
    try {
      const { data } = await this.client.read(listRetailChains({ ...this.client.options(), query: { limit: 100 } }));
      this.chains.set(data);
    } catch (error) { this.locationFeedback.set(explainProblem(error)); }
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
    } catch (error) {
      this.feedback.set(explainProblem(error));
    } finally { this.busy.set(false); }
  }

  private formText(form: FormData, name: string): string | undefined {
    return String(form.get(name) ?? '').trim() || undefined;
  }
}
