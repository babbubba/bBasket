import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, linkedSignal, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { distinctUntilChanged, map } from 'rxjs';
import { listPersonalPrices } from '../api/generated/sdk.gen';
import type { ListPersonalPricesData, PersonalFormatView, PersonalPriceView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { StatusBadge } from '../shared/ui/status-badge';
import { latestRequest, withTicket } from '../shared/latest-request';
import { basisUnit, day, decimal, historicFormat, price } from './price-display';
import { personalSeries } from './price-series';
import { PriceTrend } from './price-trend';
import { comparableReasonLabels, explainPriceProblem, personalPromotionLabels, quantityOriginLabels } from './price-text';
import { ProductChoice, ProductSearch } from './product-search';
import {
  applyQuery, currencyParam, dayParam, formValue, idParam, invertedPeriod, invertedPeriodMessage, oneOf, sameQuery, textParam,
} from './query-filters';
import { RetailerFilter } from './retailer-filter';

type Filters = NonNullable<ListPersonalPricesData['query']>;

const identities = ['Verified', 'Unresolved'] as const;
/** FASE 2 (B2-fix): aggiungere `unknown` quando il server accetta `promo=yes|no|unknown`. */
const promotionFilters = ['yes', 'no'] as const;

/** Filtri applicati, letti dall'indirizzo: sono l'unica fonte di verità di elenco, etichette e campi del form. */
interface PersonalQuery {
  q?: string;
  from?: string;
  to?: string;
  currency: string;
  identity?: typeof identities[number];
  promo?: typeof promotionFilters[number];
  chainId?: string;
  storeId?: string;
  productId?: string;
  /** Solo testo di cortesia per il filtro prodotto quando l'elenco non contiene ancora il nome dal server. */
  productName?: string;
}

function readQuery(params: ParamMap): PersonalQuery {
  return {
    q: textParam(params, 'q', 120), from: dayParam(params, 'dal'), to: dayParam(params, 'al'),
    currency: currencyParam(params) ?? 'EUR', identity: oneOf(params, 'identita', identities),
    promo: oneOf(params, 'promo', promotionFilters), chainId: idParam(params, 'insegna'),
    storeId: idParam(params, 'insegna') ? idParam(params, 'negozio') : undefined,
    productId: idParam(params, 'prodotto'), productName: idParam(params, 'prodotto') ? textParam(params, 'nome') : undefined,
  };
}

function toFilters(query: PersonalQuery): Filters {
  return {
    q: query.q, from: query.from, to: query.to, currency: query.currency, identity: query.identity, promo: query.promo,
    chainId: query.chainId, storeId: query.storeId, productId: query.productId, limit: 25,
  };
}

const matches: Record<string, string> = {
  ProductName: 'Trovato nel nome del prodotto verificato',
  PrintedText: 'Trovato nel testo stampato: il prodotto non è identificato',
};

/** «I miei prezzi»: gli acquisti confermati del proprietario, consultabili senza consenso, negozio verificato o prodotto di catalogo. */
@Component({
  selector: 'bb-personal-prices',
  imports: [NgTemplateOutlet, RouterLink, EmptyState, StatusBadge, PriceTrend, ProductSearch, RetailerFilter],
  providers: [ReceiptClient],
  templateUrl: './personal-prices.html',
  styleUrl: './prices.css',
})
export class PersonalPrices {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly requests = latestRequest();
  protected readonly principal = this.session.principal;
  protected readonly applied = toSignal(this.route.queryParamMap.pipe(map(readQuery), distinctUntilChanged(sameQuery)),
    { requireSync: true });
  protected readonly rows = signal<PersonalPriceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly feedback = signal('');
  /** Insegna e punto vendita nel form: partono dai filtri applicati e tornano a essi a ogni navigazione. */
  protected readonly chain = linkedSignal(() => this.applied().chainId ?? '');
  protected readonly store = linkedSignal(() => this.applied().storeId ?? '');
  /** Prodotto scelto nella ricerca e non ancora applicato con «Mostra acquisti». */
  protected readonly pendingProduct = linkedSignal<PersonalQuery, ProductChoice | null>({
    source: () => this.applied(), computation: () => null,
  });
  /** Etichetta del filtro prodotto applicato: il nome dal server se l'elenco lo contiene, altrimenti quello salvato nell'indirizzo. */
  protected readonly appliedProduct = computed(() => {
    const { productId, productName } = this.applied();
    if (!productId) return null;
    return this.rows().find(row => row.productId === productId)?.productName ?? productName ?? 'Prodotto selezionato';
  });
  protected readonly series = computed(() => personalSeries(this.rows()));
  protected readonly decimal = decimal;
  protected readonly price = price;
  protected readonly day = day;
  protected readonly basisUnit = basisUnit;
  protected readonly matches = matches;
  protected readonly promotions = personalPromotionLabels;
  protected readonly origins = quantityOriginLabels;
  protected readonly comparableReasons = comparableReasonLabels;

  constructor() {
    effect(() => {
      const query = this.applied();
      const owner = this.principal()?.workspaceId;
      untracked(() => this.reload(query, owner));
    });
  }

  protected chooseProduct(choice: ProductChoice | null): void {
    this.pendingProduct.set(choice);
  }

  protected async search(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (!(event.target instanceof HTMLFormElement)) return;
    const form = new FormData(event.target);
    const from = formValue(form, 'from');
    const to = formValue(form, 'to');
    if (invertedPeriod(from ?? undefined, to ?? undefined)) {
      this.feedback.set(invertedPeriodMessage);
      return;
    }
    const pending = this.pendingProduct();
    const applied = this.applied();
    await this.navigate({
      q: formValue(form, 'q'), dal: from, al: to, valuta: formValue(form, 'currency')?.toUpperCase() ?? null,
      identita: formValue(form, 'identity'), promo: formValue(form, 'promo'),
      insegna: this.chain() || null, negozio: (this.chain() && this.store()) || null,
      prodotto: pending?.id ?? applied.productId ?? null,
      nome: pending?.label ?? (applied.productId ? this.appliedProduct() : null),
    });
  }

  protected async clearProduct(): Promise<void> {
    await this.navigate({ prodotto: null, nome: null });
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    // Il pulsante è disattivato durante un caricamento: il cursore in mano sarebbe di una pagina che sta per essere sostituita.
    if (!cursor || this.busy()) return;
    await this.fetch(this.applied(), cursor);
  }

  protected retry(): void {
    this.reload(this.applied(), this.principal()?.workspaceId);
  }

  private navigate(params: Record<string, string | null>): Promise<void> {
    return applyQuery(this.router, this.route, params, () => this.retry());
  }

  /** Nuovi filtri: annulla la richiesta in volo e riparte da capo con quelli più recenti. */
  private reload(query: PersonalQuery, owner: string | null | undefined): void {
    this.rows.set([]);
    this.next.set(null);
    this.loaded.set(false);
    this.feedback.set('');
    if (!owner) {
      this.requests.cancel();
      this.busy.set(false);
      return;
    }
    if (invertedPeriod(query.from, query.to)) {
      this.requests.cancel();
      this.busy.set(false);
      this.feedback.set(invertedPeriodMessage);
      return;
    }
    void this.fetch(query);
  }

  private async fetch(query: PersonalQuery, cursor?: string): Promise<void> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listPersonalPrices({
        ...withTicket(this.client.options(), ticket), query: { ...toFilters(query), cursor },
      }));
      if (!ticket.current()) return;
      this.rows.update(current => cursor ? [...current, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      this.loaded.set(true);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainPriceProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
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
