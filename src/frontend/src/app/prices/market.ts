import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { distinctUntilChanged, map } from 'rxjs';
import { listMarketPrices, listPriceSources } from '../api/generated/sdk.gen';
import type {
  ListMarketPricesData, MarketPricesView, MarketPriceView, PriceNotComparable, PriceSeriesBasis, PriceSourcesSummaryView,
} from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { describeStore } from '../shared/store-text';
import { EmptyState } from '../shared/ui/empty-state';
import { StatusBadge } from '../shared/ui/status-badge';
import { latestRequest, withTicket } from '../shared/latest-request';
import { day } from '../shared/dates';
import { basisUnit, decimal, historicFormat, normalizedPrice, saleUnitLabel } from './price-display';
import { marketSeries } from './price-series';
import { PriceTrend } from './price-trend';
import { bases, basisLabels, promotionLabels, sourceReasonLabel } from './price-text';
import { ProductChoice, ProductSearch } from './product-search';
import {
  applyQuery, currencyParam, currencyQuery, dayParam, defaultCurrency, formValue, idParam, invertedPeriod, invertedPeriodMessage,
  oneOf, sameQuery, textParam,
} from './query-filters';
import { RetailerFilter } from './retailer-filter';

type MarketFilters = NonNullable<ListMarketPricesData['query']>;

const promotions = ['Regular', 'GeneralPromotion', 'Any'] as const;
/** Condizione senza parametro nell'indirizzo: il prezzo ordinario, come la prima voce del form. */
const defaultPromotion = 'Regular';
const qualities = ['Normalized', 'PackPrice'] as const;

/** Filtri applicati, letti dall'indirizzo (`?ambito=mercato&prodotto=…`): unica fonte di verità di risultati e form. */
interface MarketQuery {
  product: ProductChoice | null;
  from?: string;
  to?: string;
  chainId?: string;
  storeId?: string;
  currency: string;
  basis?: PriceSeriesBasis;
  /** Senza parametro: prezzo ordinario, come la prima voce del form. */
  promo: typeof promotions[number];
  quality?: typeof qualities[number];
  formatId?: string;
  order: 'date' | 'price';
}

function readQuery(params: ParamMap): MarketQuery {
  const id = idParam(params, 'prodotto');
  const kind = params.get('tipo') === 'famiglia' ? 'family' : 'product';
  const chainId = idParam(params, 'insegna');
  return {
    product: id ? { kind, id, label: textParam(params, 'nome') ?? '' } : null,
    from: dayParam(params, 'dal'), to: dayParam(params, 'al'), chainId, storeId: chainId ? idParam(params, 'negozio') : undefined,
    currency: currencyParam(params) ?? defaultCurrency, basis: oneOf(params, 'base', bases),
    promo: oneOf(params, 'promo', promotions) ?? defaultPromotion,
    quality: oneOf(params, 'qualita', qualities), formatId: idParam(params, 'formato'),
    order: params.get('ordine') === 'prezzo' ? 'price' : 'date',
  };
}

function toFilters(query: MarketQuery, product: ProductChoice): MarketFilters {
  const scope = product.kind === 'family' ? { merchandiseProductId: product.id } : { productId: product.id };
  return {
    ...scope, from: query.from, to: query.to, chainId: query.chainId, storeId: query.storeId, currency: query.currency,
    basis: query.basis, promo: query.promo, quality: query.quality, formatId: query.formatId, order: query.order, limit: 25,
  };
}

/** Motivo per cui il server non ordina le osservazioni per prezzo: mappa esaustiva dell'enum del contratto. */
const comparisonReasons: Record<PriceNotComparable, string> = {
  NoObservations: 'Non ci sono osservazioni da confrontare.',
  PriceUnknown: 'Alcune osservazioni non hanno un prezzo normalizzato: scegli una base di confronto o la qualità «prezzo normalizzato».',
  PromotionOutsidePolicy: 'Scegli una sola condizione di promozione.',
  DifferentMerchandise: 'Le osservazioni si riferiscono a prodotti non confrontabili.',
  IncompatibleCurrency: 'Scegli una sola valuta.',
  IncompatibleBasis: 'Scegli una sola base di confronto.',
  PackFormatDiffers: 'Per confrontare i prezzi a confezione serve lo stesso formato verificato.',
};

/** «Mercato condiviso»: osservazioni pubblicate da tutti, solo per prodotti verificati; mai righe o scontrini privati. */
@Component({
  selector: 'bb-market-prices',
  imports: [NgTemplateOutlet, RouterLink, EmptyState, StatusBadge, PriceTrend, ProductSearch, RetailerFilter],
  providers: [ApiClient],
  templateUrl: './market.html',
  styleUrl: './prices.css',
})
export class Market {
  private readonly client = inject(ApiClient);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly requests = latestRequest();
  private readonly sourceRequests = latestRequest();
  protected readonly applied = toSignal(this.route.queryParamMap.pipe(map(readQuery), distinctUntilChanged(sameQuery)),
    { requireSync: true });
  /** Prodotto scelto nella ricerca e non ancora applicato con «Mostra prezzi». */
  protected readonly pendingProduct = linkedSignal<MarketQuery, ProductChoice | null>({
    source: () => this.applied(), computation: () => null,
  });
  protected readonly product = computed(() => this.pendingProduct() ?? this.applied().product);
  protected readonly chain = linkedSignal(() => this.applied().chainId ?? '');
  protected readonly store = linkedSignal(() => this.applied().storeId ?? '');
  protected readonly results = signal<MarketPricesView | null>(null);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  /** Errore di validazione del periodo: legato ai campi data, non è un errore del server e non offre «Riprova». */
  protected readonly periodError = signal('');
  protected readonly periodErrorId = 'market-period-error';
  protected readonly sources = signal<PriceSourcesSummaryView | null>(null);
  protected readonly sourcesFailed = signal(false);
  protected readonly normalizedPrice = normalizedPrice;
  protected readonly saleUnit = saleUnitLabel;
  protected readonly decimal = decimal;
  protected readonly day = day;
  protected readonly basisUnit = basisUnit;
  protected readonly bases = bases;
  protected readonly basisLabels = basisLabels;
  protected readonly series = computed(() => marketSeries(this.results()?.items ?? []));
  protected readonly sortingByPrice = computed(() => this.applied().order === 'price');
  protected readonly comparingFormat = computed(() => this.applied().formatId);
  /** Nome del prodotto applicato: quello del server quando ci sono osservazioni, altrimenti quello salvato nell'indirizzo. */
  protected readonly appliedLabel = computed(() => {
    const product = this.applied().product;
    if (!product) return '';
    const first = this.results()?.items[0];
    const fromServer = product.kind === 'family' ? first?.merchandiseName : first?.productName;
    return fromServer || product.label || (product.kind === 'family' ? 'Famiglia selezionata' : 'Prodotto selezionato');
  });
  /** Filtri che restringono davvero il risultato: l'ordinaria condizione di default conta, perché esclude le promozioni. */
  protected readonly restrictive = computed(() => {
    const filters = this.applied();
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

  constructor() {
    effect(() => {
      const query = this.applied();
      const owner = this.session.principal()?.workspaceId;
      untracked(() => this.reload(query, owner));
    });
  }

  protected pick(choice: ProductChoice | null): void {
    this.pendingProduct.set(choice);
  }

  protected async searchPrices(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const product = this.product();
    if (!product || !(event.target instanceof HTMLFormElement)) return;
    const form = new FormData(event.target);
    const from = formValue(form, 'from');
    const to = formValue(form, 'to');
    if (invertedPeriod(from ?? undefined, to ?? undefined)) {
      this.periodError.set(invertedPeriodMessage);
      return;
    }
    this.periodError.set('');
    const promo = formValue(form, 'promo');
    // Una nuova ricerca riparte dall'ordine per data e da tutti i formati, come la prima interrogazione. I valori di default
    // non si scrivono: l'indirizzo cambia solo per un filtro reale.
    await this.navigate({
      prodotto: product.id, tipo: product.kind === 'family' ? 'famiglia' : null, nome: product.label || null,
      dal: from, al: to, insegna: this.chain() || null, negozio: (this.chain() && this.store()) || null,
      valuta: currencyQuery(formValue(form, 'currency')), base: formValue(form, 'basis'),
      promo: promo === defaultPromotion ? null : promo, qualita: formValue(form, 'quality'), formato: null, ordine: null,
    });
  }

  protected async sort(): Promise<void> {
    await this.navigate({ ordine: this.sortingByPrice() ? null : 'prezzo' });
  }

  protected async compareFormat(formatId?: string): Promise<void> {
    await this.navigate({ formato: formatId ?? null, ordine: null });
  }

  protected async more(): Promise<void> {
    const product = this.applied().product;
    const cursor = this.results()?.nextCursor;
    // Il pulsante è disattivato durante un caricamento: il cursore in mano sarebbe di una pagina che sta per essere sostituita.
    if (!product || !cursor || this.busy()) return;
    await this.fetch(this.applied(), product, cursor);
  }

  protected retry(): void {
    this.reload(this.applied(), this.session.principal()?.workspaceId);
  }

  protected reason(reason: PriceNotComparable | null): string {
    // La mappa è esaustiva sull'enum generato; il fallback copre un valore aggiunto dal server prima della rigenerazione del client.
    return (reason && comparisonReasons[reason]) ?? 'Le osservazioni disponibili hanno condizioni di confronto diverse.';
  }

  /** Il contesto di ng-template non è tipizzato: il metodo riporta l'enum del contratto. */
  protected promotionLabel(row: MarketPriceView): string {
    return promotionLabels[row.promotion];
  }

  /** Il nome dell'insegna è già il titolo della rilevazione: qui solo il punto vendita. */
  protected place(row: MarketPriceView): string {
    return describeStore({ address: row.storeAddress, city: row.storeCity });
  }

  protected format(row: MarketPriceView): string {
    return historicFormat(row.formatNetQuantity, row.formatNetUnit, row.formatDrainedQuantity,
      row.formatDrainedUnit, row.formatPackCount, row.formatQuantityPerPiece, row.formatPerPieceUnit);
  }

  /** «Rimuovi» sul filtro insegna o punto vendita applicato: tolto subito dai risultati, come il filtro formato. */
  protected async clearRetailer(chain: boolean): Promise<void> {
    await this.navigate(chain ? { insegna: null, negozio: null } : { negozio: null });
  }

  private navigate(params: Record<string, string | null>): Promise<void> {
    return applyQuery(this.router, this.route, params, readQuery, () => this.retry());
  }

  /** Nuovi filtri: annulla le richieste in volo e riparte con quelli più recenti; i risultati precedenti non restano visibili. */
  private reload(query: MarketQuery, owner: string | null | undefined): void {
    this.results.set(null);
    this.feedback.set('');
    this.periodError.set('');
    this.sourceRequests.cancel();
    this.sources.set(null);
    this.sourcesFailed.set(false);
    if (!owner || !query.product || invertedPeriod(query.from, query.to)) {
      this.requests.cancel();
      this.busy.set(false);
      // Periodo invertito arrivato dall'indirizzo: è un errore dei campi data, il server non viene interrogato.
      if (owner && query.product) this.periodError.set(invertedPeriodMessage);
      return;
    }
    void this.fetch(query, query.product);
  }

  private async fetch(query: MarketQuery, product: ProductChoice, cursor?: string): Promise<void> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listMarketPrices({
        ...withTicket(this.client.options(), ticket), query: { ...toFilters(query, product), cursor },
      }));
      if (!ticket.current()) return;
      const previous = cursor ? this.results()?.items ?? [] : [];
      this.results.set({ ...data, items: [...previous, ...data.items] });
      if (!data.items.length && !cursor) void this.loadSources();
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
  }

  /** Diagnostica leggera per lo stato vuoto: solo il riepilogo delle proprie fonti, mai dati di altri. */
  private async loadSources(): Promise<void> {
    const ticket = this.sourceRequests.begin();
    this.sourcesFailed.set(false);
    try {
      const { data } = await this.client.read(listPriceSources({
        ...withTicket(this.client.options(), ticket), query: { current: true, limit: 1 },
      }));
      if (ticket.current()) this.sources.set(data.summary);
    } catch {
      if (!ticket.current()) return;
      this.sources.set(null);
      this.sourcesFailed.set(true);
    }
  }
}
