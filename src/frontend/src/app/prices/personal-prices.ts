import { NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, linkedSignal, signal, untracked, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { distinctUntilChanged, map } from 'rxjs';
import { listPersonalPrices } from '../api/generated/sdk.gen';
import type {
  ListPersonalPricesData, PersonalFormatView, PersonalPriceIdentity, PersonalPriceView, PriceSeriesBasis,
} from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient } from '../shared/api-client';
import { latestRequest, withTicket } from '../shared/latest-request';
import { explainProblem } from '../shared/problems';
import { describeChainStore } from '../shared/store-text';
import { EmptyState } from '../shared/ui/empty-state';
import { StatusBadge } from '../shared/ui/status-badge';
import { day } from '../shared/dates';
import { basisUnit, decimal, historicFormat, normalizedPrice, price, saleUnitLabel } from './price-display';
import { personalSeries } from './price-series';
import { PriceTrend } from './price-trend';
import {
  bases, basisLabels, comparableReasonLabels, identityLabels, matchLabels, personalPromotionFilters, personalPromotionLabels,
  quantityOriginLabels,
} from './price-text';
import { ProductChoice, ProductSearch } from './product-search';
import {
  applyQuery, currencyParam, currencyQuery, dayParam, defaultCurrency, formValue, idParam, invertedPeriod, invertedPeriodMessage,
  oneOf, sameQuery, textParam,
} from './query-filters';
import { RetailerFilter } from './retailer-filter';

type Filters = NonNullable<ListPersonalPricesData['query']>;
type PromotionFilter = keyof typeof personalPromotionFilters;

const identities = Object.keys(identityLabels) as PersonalPriceIdentity[];
const promotionFilters = Object.keys(personalPromotionFilters) as PromotionFilter[];
/** Pagine vuote (con cursore) seguite in automatico in un solo caricamento, oltre la prima. */
const emptyPagesFollowed = 4;

/** Testo dell'esito di un caricamento per il contenitore `role="status"`. */
function roundOutcome(more: boolean, found: number, hasNext: boolean): string {
  if (found > 0) {
    if (!more) return '';
    const loaded = found === 1 ? '1 acquisto caricato.' : `${found} acquisti caricati.`;
    return hasNext ? loaded : `${loaded} Non ci sono altri acquisti con questi filtri.`;
  }
  if (hasNext) {
    return more
      ? 'Nessun altro acquisto nella parte di storico esaminata: puoi continuare negli acquisti più vecchi.'
      : 'Nessun acquisto nella parte di storico esaminata: puoi continuare la ricerca negli acquisti più vecchi.';
  }
  return more ? 'Non ci sono altri acquisti con questi filtri.' : '';
}
/**
 * Filtri applicati, letti dall'indirizzo: sono l'unica fonte di verità di elenco, etichette e campi del form. L'indirizzo porta
 * solo id, enum, date, valuta e il nome di catalogo del prodotto: il testo libero cercato no, perché può essere testo stampato.
 */
interface PersonalQuery {
  from?: string;
  to?: string;
  currency: string;
  identity?: PersonalPriceIdentity;
  promo?: PromotionFilter;
  basis?: PriceSeriesBasis;
  chainId?: string;
  storeId?: string;
  productId?: string;
  /** Solo testo di cortesia per il filtro prodotto quando l'elenco non contiene ancora il nome dal server. */
  productName?: string;
  formatId?: string;
}

function readQuery(params: ParamMap): PersonalQuery {
  const chainId = idParam(params, 'insegna');
  const productId = idParam(params, 'prodotto');
  return {
    from: dayParam(params, 'dal'), to: dayParam(params, 'al'),
    currency: currencyParam(params) ?? defaultCurrency, identity: oneOf(params, 'identita', identities),
    promo: oneOf(params, 'promo', promotionFilters), basis: oneOf(params, 'base', bases),
    chainId, storeId: chainId ? idParam(params, 'negozio') : undefined,
    productId, productName: productId ? textParam(params, 'nome') : undefined, formatId: idParam(params, 'formato'),
  };
}

function toFilters(query: PersonalQuery, text: string | undefined): Filters {
  return {
    q: text, from: query.from, to: query.to, currency: query.currency, identity: query.identity, promo: query.promo,
    basis: query.basis, chainId: query.chainId, storeId: query.storeId, productId: query.productId, formatId: query.formatId,
    limit: 25,
  };
}

/** «I miei prezzi»: gli acquisti confermati del proprietario, consultabili senza consenso, punto vendita verificato o prodotto di catalogo. */
@Component({
  selector: 'bb-personal-prices',
  imports: [NgTemplateOutlet, RouterLink, EmptyState, StatusBadge, PriceTrend, ProductSearch, RetailerFilter],
  providers: [ApiClient],
  templateUrl: './personal-prices.html',
  styleUrl: './prices.css',
})
export class PersonalPrices {
  private readonly client = inject(ApiClient);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly injector = inject(Injector);
  private readonly requests = latestRequest();
  protected readonly principal = this.session.principal;
  protected readonly applied = toSignal(this.route.queryParamMap.pipe(map(readQuery), distinctUntilChanged(sameQuery)),
    { requireSync: true });
  /**
   * Testo cercato applicato: stato della pagina, mai nell'indirizzo (resta anche con Indietro/Avanti finché non lo cambi).
   * Lo legge solo il caricamento, quindi cambiarlo insieme all'indirizzo produce una sola richiesta.
   */
  private readonly text = signal<string | undefined>(undefined);
  /** Filtri dell'elenco mostrato: «Carica altri» prosegue esattamente quelli, anche se nel frattempo è cambiato qualcosa. */
  private listed: Filters | null = null;
  protected readonly searchText = this.text.asReadonly();
  protected readonly rows = signal<PersonalPriceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  /**
   * Esito dell'ultimo caricamento per il contenitore `role="status"` sempre presente: «Carica altri», «Continua la ricerca» e il
   * giro automatico sulle pagine vuote. Vuoto quando parlano già i risultati o lo stato della pagina.
   */
  protected readonly roundStatus = signal('');
  private readonly roundStatusNote = viewChild<ElementRef<HTMLElement>>('roundStatusNote');
  protected readonly feedback = signal('');
  /** Errore di validazione del periodo: legato ai campi data, non è un errore del server e non offre «Riprova». */
  protected readonly periodError = signal('');
  protected readonly periodErrorId = 'personal-period-error';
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
  /** Etichetta del filtro formato applicato, dal formato storico di una riga dell'elenco. */
  protected readonly appliedFormat = computed(() => {
    const { formatId } = this.applied();
    if (!formatId) return null;
    const row = this.rows().find(item => item.formatId === formatId);
    return (row && this.format(row.format)) || 'Formato selezionato';
  });
  protected readonly series = computed(() => personalSeries(this.rows()));
  protected readonly decimal = decimal;
  protected readonly price = price;
  protected readonly normalizedPrice = normalizedPrice;
  protected readonly saleUnit = saleUnitLabel;
  protected readonly day = day;
  protected readonly basisUnit = basisUnit;
  protected readonly bases = bases;
  protected readonly basisLabels = basisLabels;
  protected readonly promotionFilters = promotionFilters;
  protected readonly promotionFilterLabels = personalPromotionFilters;
  protected readonly origins = quantityOriginLabels;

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
      this.periodError.set(invertedPeriodMessage);
      return;
    }
    this.periodError.set('');
    const pending = this.pendingProduct();
    const applied = this.applied();
    const product = pending?.id ?? applied.productId ?? null;
    this.text.set(formValue(form, 'q')?.slice(0, 120) ?? undefined);
    await this.navigate({
      dal: from, al: to, valuta: currencyQuery(formValue(form, 'currency')),
      identita: formValue(form, 'identity'), promo: formValue(form, 'promo'), base: formValue(form, 'basis'),
      insegna: this.chain() || null, negozio: (this.chain() && this.store()) || null,
      prodotto: product, nome: pending?.label ?? (applied.productId ? this.appliedProduct() : null),
      // Un formato appartiene a un prodotto: cambiando prodotto il filtro formato decade.
      formato: product === applied.productId ? applied.formatId ?? null : null,
    });
  }

  protected async clearProduct(): Promise<void> {
    await this.navigate({ prodotto: null, nome: null, formato: null });
  }

  protected async filterFormat(formatId: string): Promise<void> {
    await this.navigate({ formato: formatId });
  }

  protected async clearFormat(): Promise<void> {
    await this.navigate({ formato: null });
  }

  /**
   * «Carica altri acquisti» / «Continua la ricerca»: il pulsante resta in pagina con `aria-disabled` durante un caricamento (il
   * cursore in mano sarebbe di una pagina che sta per essere sostituita). Se sparisce (pagine finite, o il primo risultato prende
   * il posto dello stato vuoto) il focus va sull'esito annunciato, solo se questa richiesta è ancora quella attuale.
   */
  protected async more(): Promise<void> {
    const cursor = this.next();
    const filters = this.listed;
    if (!cursor || !filters || this.busy()) return;
    const before = this.rows().length;
    if (await this.fetch(filters, cursor) && (!this.next() || (before === 0 && this.rows().length > 0))) {
      afterNextRender({ write: () => this.roundStatusNote()?.nativeElement.focus() }, { injector: this.injector });
    }
  }

  protected retry(): void {
    this.reload(this.applied(), this.principal()?.workspaceId);
  }

  /** «Rimuovi» sul filtro insegna o punto vendita applicato: tolto subito dai risultati, come il filtro formato. */
  protected async clearRetailer(chain: boolean): Promise<void> {
    await this.navigate(chain ? { insegna: null, negozio: null } : { negozio: null });
  }

  private navigate(params: Record<string, string | null>): Promise<void> {
    return applyQuery(this.router, this.route, params, readQuery, () => this.retry());
  }

  /** Nuovi filtri: annulla la richiesta in volo e riparte da capo con quelli più recenti (testo cercato compreso). */
  private reload(query: PersonalQuery, owner: string | null | undefined): void {
    this.rows.set([]);
    this.next.set(null);
    this.loaded.set(false);
    this.roundStatus.set('');
    this.feedback.set('');
    this.periodError.set('');
    this.listed = null;
    if (!owner || invertedPeriod(query.from, query.to)) {
      this.requests.cancel();
      this.busy.set(false);
      // Periodo invertito arrivato dall'indirizzo: è un errore dei campi data, il server non viene interrogato.
      if (owner) this.periodError.set(invertedPeriodMessage);
      return;
    }
    this.listed = toFilters(query, this.text());
    void this.fetch(this.listed);
  }

  /**
   * Il server esamina un numero limitato di acquisti per richiesta: una pagina può tornare vuota con un cursore. Le pagine
   * vuote si seguono da sole fino a {@link emptyPagesFollowed}, poi la scelta di continuare resta all'utente.
   * `true` se l'esito è stato applicato (richiesta ancora attuale e riuscita).
   */
  private async fetch(filters: Filters, cursor?: string): Promise<boolean> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    this.feedback.set('');
    this.roundStatus.set(cursor === undefined ? '' : 'Caricamento di altri acquisti…');
    try {
      let pageCursor = cursor;
      let append = cursor !== undefined;
      let found = 0;
      for (let page = 0; page <= emptyPagesFollowed; page += 1) {
        const { data } = await this.client.read(listPersonalPrices({
          ...withTicket(this.client.options(), ticket), query: { ...filters, cursor: pageCursor },
        }));
        if (!ticket.current()) return false;
        this.rows.update(current => append ? [...current, ...data.items] : data.items);
        this.next.set(data.nextCursor);
        found += data.items.length;
        if (found > 0 || !data.nextCursor) break;
        pageCursor = data.nextCursor;
        append = true;
      }
      // Solo a giro concluso: durante le pagine vuote seguite in automatico resta lo stato di caricamento.
      this.loaded.set(true);
      this.roundStatus.set(roundOutcome(cursor !== undefined, found, this.next() !== null));
      return true;
    } catch (error) {
      if (ticket.current()) {
        this.feedback.set(explainProblem(error));
        this.roundStatus.set('');
      }
      return false;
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

  // Etichette tipizzate: il contesto di ng-template non è tipizzato, i metodi riportano gli enum del contratto.
  protected identityLabel(row: PersonalPriceView): string {
    return identityLabels[row.identity];
  }

  protected promotionLabel(row: PersonalPriceView): string {
    return personalPromotionLabels[row.promotion];
  }

  protected matchLabel(row: PersonalPriceView): string {
    return row.matchedOn ? matchLabels[row.matchedOn] : '';
  }

  protected reasonLabel(row: PersonalPriceView): string {
    return row.comparableReason ? comparableReasonLabels[row.comparableReason] : '';
  }

  protected location(row: PersonalPriceView): string {
    if (row.chain || row.storeAddress || row.storeCity) {
      return describeChainStore(row.chain, { address: row.storeAddress, city: row.storeCity });
    }
    return row.printedMerchant ? `${row.printedMerchant} (non verificato)` : 'Punto vendita ignoto';
  }

  /**
   * Prezzi unitari solo se il server li dichiara confrontabili: con quantità ignota `prices` è vuoto e resta il netto della
   * riga, che è sempre mostrato.
   */
  protected showUnitPrices(row: PersonalPriceView): boolean {
    return row.comparable && row.prices.length > 0;
  }

  protected shownPrinted(row: PersonalPriceView): string | null {
    const printed = row.printedDescription?.trim();
    if (!printed) return null;
    return this.identified(row) && printed.toLowerCase() === (row.name ?? '').toLowerCase() ? null : printed;
  }
}
