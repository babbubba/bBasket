import { DatePipe } from '@angular/common';
import { afterNextRender, Component, effect, ElementRef, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import {
  approveProposalBundle, getCommercialProduct, getRetailChain, getRetailerLegalEntity, getStore, getSubmittedProposalBundle, listBrands,
  listCatalogReviewItems, listRetailChains, listRetailerLegalEntities, listSubmittedProposalBundles,
  rejectProposalBundle, reportProposalBundleConflict, resolveCatalogReviewItem, searchCommercialProducts, searchStores,
} from '../api/generated/sdk.gen';
import type {
  CatalogReviewItemView, RetailChainView, RetailerLegalEntityView, ReviewBundleSummary, ReviewBundleView, ReviewItemView, ReviewMappingInput, StoreView,
} from '../api/generated/types.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { latestRequest, RequestTicket, withTicket } from '../shared/latest-request';
import { RetailerDirectory } from '../shared/retailer-directory';
import { catalogReviewReason, describeStore, storeSearchContext, storeSearchHint, storeSearchText } from '../shared/store-text';
import { RetailerAdmin } from './retailer-admin';
import { explainProblem, itemTypes } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';
import { BasisLike, NutritionTable } from '../shared/nutrition';

type Tab = 'proposte' | 'sospesi' | 'insegne';
interface Reuse { id: string; name: string; version: number | string | null; }
interface Choice { id: string; name: string; detail?: string; }
interface Ref { id: string | null; key: string | null; }
interface Payload {
  chain: Ref | null; legalEntity: Ref | null; name: string | null; legalName: string | null; vatNumber: string | null;
  country: string | null; storeCode: string | null; address: string | null; city: string | null; postalCode: string | null;
}
/** Conflitto di approvazione (409) con la voce indicata dal server e i record esistenti con cui collide. */
interface Conflict { code: string; key: string | null; }
interface StoreSearch { chainId: string; q: string; next: string | null; }

const retailerTypes = new Set(['RetailChain', 'RetailerLegalEntity', 'Store']);
const conflictCodes = new Set(['retailer_match_ambiguous', 'store_address_conflict', 'retail_chain_alias_match']);
const storePage = 20;

const fieldLabels: Record<string, string> = {
  name: 'Nome', country: 'Paese', variant: 'Variante', netQuantity: 'Netto', netUnit: 'Unità netta', packCount: 'Pezzi',
  saleUnit: 'Unità di vendita', validFrom: 'Valido dal', validTo: 'Valido fino al', gtin: 'GTIN', rawExample: 'Testo stampato',
  printedCode: 'Codice stampato', aliases: 'Alias', synonyms: 'Sinonimi', legalName: 'Ragione sociale', vatNumber: 'Partita IVA',
  storeCode: 'Codice del punto vendita', address: 'Indirizzo', city: 'Città', postalCode: 'CAP',
};
const retailerFields = new Set(['name', 'country', 'aliases', 'legalName', 'vatNumber', 'storeCode', 'address', 'city', 'postalCode']);

function record(value: unknown): Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : {};
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.trim() ? value : null;
}

function ref(value: unknown): Ref | null {
  const raw = record(value);
  const id = text(raw['id']);
  const key = text(raw['key']);
  return id || key ? { id, key } : null;
}

/** Contenuto di una voce di insegna, società o punto vendita letto in modo tipizzato dal JSON della proposta. */
function payloadOf(item: ReviewItemView): Payload {
  const raw = record(item.fields);
  return {
    chain: ref(raw['chain']), legalEntity: ref(raw['legalEntity']), name: text(raw['name']), legalName: text(raw['legalName']),
    vatNumber: text(raw['vatNumber']), country: text(raw['country']), storeCode: text(raw['storeCode']), address: text(raw['address']),
    city: text(raw['city']), postalCode: text(raw['postalCode']),
  };
}

function chainChoice(row: RetailChainView): Choice {
  return { id: row.id, name: `${row.canonicalName} (${row.country})`, detail: row.aliases.length ? `Alias: ${row.aliases.join(', ')}` : undefined };
}

function legalChoice(row: RetailerLegalEntityView): Choice {
  return { id: row.id, name: `${row.legalName} (${row.country})`, detail: row.vatNumber ? `P. IVA ${row.vatNumber}` : undefined };
}

function storeChoice(row: StoreView): Choice {
  return { id: row.id, name: describeStore(row) };
}

@Component({
  selector: 'basket-curation',
  imports: [DatePipe, PageHeader, StatusBadge, NutritionTable, RetailerAdmin],
  providers: [ApiClient, ProductDirectory, RetailerDirectory],
  templateUrl: './curation.html',
  styleUrls: ['../catalog/catalog-ui.css'],
})
export class Curation {
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly client = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly searchRequest = latestRequest();
  protected readonly directory = inject(ProductDirectory);
  protected readonly retailers = inject(RetailerDirectory);
  protected readonly types = itemTypes;
  protected readonly tab = signal<Tab>('proposte');
  protected readonly queue = signal<ReviewBundleSummary[]>([]);
  protected readonly bundle = signal<ReviewBundleView | null>(null);
  protected readonly reuse = signal<ReadonlyMap<string, Reuse>>(new Map());
  protected readonly searching = signal<string | null>(null);
  protected readonly searchText = signal('');
  protected readonly searchBusy = signal(false);
  protected readonly choices = signal<Choice[] | null>(null);
  private readonly storeSearch = signal<StoreSearch | null>(null);
  protected readonly moreStores = signal(false);
  protected readonly suggestions = signal<ReadonlyMap<string, Choice[]>>(new Map());
  protected readonly conflict = signal<Conflict | null>(null);
  protected readonly reasonText = signal('');
  protected readonly deciding = signal<'reject' | 'conflict' | null>(null);
  protected readonly records = signal<CatalogReviewItemView[]>([]);
  protected readonly showResolved = signal(false);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly recordReason = catalogReviewReason;
  private readonly bundleHeading = viewChild<ElementRef<HTMLElement>>('bundleHeading');
  private readonly queueHeading = viewChild<ElementRef<HTMLElement>>('queueHeading');
  private readonly conflictNotice = viewChild<ElementRef<HTMLElement>>('conflictNotice');
  private readonly reuseSearch = viewChild<ElementRef<HTMLInputElement>>('reuseSearch');
  protected readonly storeSearchHint = storeSearchHint;

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.loadQueue());
    });
  }

  protected show(tab: Tab): void {
    this.tab.set(tab);
    this.feedback.set('');
    this.notice.set('');
    if (tab === 'proposte') void this.loadQueue();
    else if (tab === 'sospesi') void this.loadRecords();
  }

  protected async loadQueue(): Promise<void> {
    await this.run(() => this.fetchQueue());
    // Collegamento diretto da «Le mie proposte»: ?bundle=<id> apre la proposta in attesa indicata.
    const wanted = this.route.snapshot.queryParamMap.get('bundle');
    if (wanted && !this.bundle() && this.queue().some(row => row.id === wanted)) await this.openBundle(wanted);
  }

  protected loadRecords(): Promise<void> {
    return this.run(() => this.fetchRecords());
  }

  /** Coda delle proposte, senza la guardia di {@link run}: la usano anche le decisioni, che sono già dentro `run`. */
  private async fetchQueue(): Promise<void> {
    this.queue.set((await this.client.read(listSubmittedProposalBundles({ ...this.client.options(), query: { limit: 50 } }))).data);
  }

  /** Record sospesi con i nomi leggibili (prodotto, insegna, punto vendita, società); come {@link fetchQueue}, senza guardia. */
  private async fetchRecords(): Promise<void> {
    const { data } = await this.client.read(listCatalogReviewItems({ ...this.client.options(),
      query: { includeResolved: this.showResolved(), limit: 50 } }));
    this.records.set(data);
    const ids = (type: string) => data.filter(row => row.entityType === type).map(row => row.entityId);
    await Promise.all([
      this.directory.ensure(ids('CommercialProduct')),
      this.retailers.ensureChains(ids('RetailChain')),
      this.retailers.ensureStores(ids('Store')),
      this.retailers.ensureLegalEntities(ids('RetailerLegalEntity')),
    ]);
  }

  protected toggleResolved(): void {
    this.showResolved.update(value => !value);
    void this.loadRecords();
  }

  protected openBundle(id: string): Promise<void> {
    this.reuse.set(new Map());
    this.suggestions.set(new Map());
    this.conflict.set(null);
    this.closeSearch();
    this.deciding.set(null);
    this.reasonText.set('');
    return this.run(async () => {
      const { data } = await this.client.read(getSubmittedProposalBundle({ ...this.client.options(), path: { id } }));
      this.bundle.set(data);
      this.focus(this.bundleHeading);
      await this.directory.ensure(data.items.map(item => this.nutrition(item)?.productId));
      await this.retailers.ensureChains(data.items.map(item => this.payload(item).chain?.id));
    });
  }

  protected closeBundle(): void {
    this.closeSearch();
    this.bundle.set(null);
    this.focus(this.queueHeading);
  }

  protected fields(item: ReviewItemView): { label: string; value: string }[] {
    const raw = record(item.fields);
    return Object.entries(raw)
      .filter(([key, value]) => key in fieldLabels && !(retailerTypes.has(item.type) && !retailerFields.has(key)) && value !== null && value !== undefined && value !== ''
        && !(Array.isArray(value) && !value.length))
      .map(([key, value]) => ({ label: fieldLabels[key] ?? key, value: Array.isArray(value) ? value.join(', ') : String(value) }));
  }

  // Nutrition bundle items carry only the validated table (fields.profile) and global product ids: no images or workspace data.
  protected nutrition(item: ReviewItemView): { productId: string | null; formatId: string | null; validFrom: string | null; bases: BasisLike[] } | null {
    if (item.type !== 'NutritionProfile') return null;
    const raw = (item.fields ?? {}) as { product?: { id?: string | null }; format?: { id?: string | null } | null;
      profile?: { validFrom?: string | null; bases?: BasisLike[] } };
    return { productId: raw.product?.id ?? null, formatId: raw.format?.id ?? null, validFrom: raw.profile?.validFrom ?? null,
      bases: raw.profile?.bases ?? [] };
  }

  protected reusable(item: ReviewItemView): boolean {
    return item.type === 'Brand' || item.type === 'CommercialProduct' || retailerTypes.has(item.type);
  }

  protected isRetailer(item: ReviewItemView): boolean { return retailerTypes.has(item.type); }

  protected payload(item: ReviewItemView): Payload { return payloadOf(item); }

  /** Titolo italiano di una voce di insegna, società o punto vendita (la descrizione del server è in inglese). */
  protected retailerTitle(item: ReviewItemView): string {
    const p = this.payload(item);
    switch (item.type) {
      case 'RetailChain': return `${p.name ?? ''}${p.country ? ` (${p.country})` : ''}`;
      case 'RetailerLegalEntity': return `${p.legalName ?? p.name ?? ''}${p.vatNumber ? ` · P. IVA ${p.vatNumber}` : ''}`;
      default: return describeStore(p);
    }
  }

  /** Insegna o società a cui un punto vendita si riferisce: voce della stessa proposta o record del catalogo. */
  protected refLabel(bundle: ReviewBundleView, value: Ref | null, kind: 'chain' | 'legal'): string {
    if (!value) return '';
    if (value.key) {
      const other = bundle.items.find(row => row.key === value.key);
      return other ? `${this.retailerTitle(other)} (nuova, nella stessa proposta)` : '';
    }
    if (!value.id) return '';
    return kind === 'chain' ? this.retailers.chainName(value.id) : 'Società già nel catalogo';
  }

  /** Apre o chiude la ricerca per riuso di una voce, precompilata con il solo nome o indirizzo (testo che la ricerca trova). */
  protected toggleSearch(item: ReviewItemView): void {
    if (this.searching() === item.key) { this.closeSearch(); return; }
    this.closeSearch();
    this.searching.set(item.key);
    this.searchText.set(this.seed(item));
  }

  private closeSearch(): void {
    this.searchRequest.cancel();
    this.searching.set(null);
    this.searchText.set('');
    this.choices.set(null);
    this.storeSearch.set(null);
    this.moreStores.set(false);
    this.searchBusy.set(false);
  }

  private seed(item: ReviewItemView): string {
    const p = this.payload(item);
    switch (item.type) {
      case 'RetailChain': return p.name ?? '';
      case 'RetailerLegalEntity': return p.legalName ?? p.name ?? '';
      case 'Store': return p.address ?? p.storeCode ?? p.postalCode ?? p.city ?? '';
      default: return '';
    }
  }

  // Optional reuse of an existing canonical record, found with a catalog search.
  protected async search(item: ReviewItemView): Promise<void> {
    const q = this.searchText().trim();
    // Testo non cercabile fra i punti vendita: il suggerimento è già accanto al campo, la ricerca precedente resta com'è.
    // «Cerca» resta attivo per la tastiera (`aria-disabled`) durante una ricerca: la guardia evita una seconda richiesta.
    if (!q || this.searchBusy() || this.storeTooShort(item)) return;
    const ticket = this.searchRequest.begin();
    this.searchBusy.set(true);
    this.feedback.set('');
    this.storeSearch.set(null);
    this.moreStores.set(false);
    try {
      const options = withTicket(this.client.options(), ticket);
      let found: Choice[];
      if (item.type === 'RetailChain') {
        found = (await this.client.read(listRetailChains({ ...options, query: { q, limit: 10 } }))).data.map(chainChoice);
      } else if (item.type === 'RetailerLegalEntity') {
        found = (await this.client.read(listRetailerLegalEntities({ ...options, query: { q, limit: 10 } }))).data.map(legalChoice);
      } else if (item.type === 'Store') {
        const chainId = this.chainOf(this.payload(item));
        if (!chainId) { found = []; }
        else {
          this.storeSearch.set({ chainId, q, next: null });
          found = await this.storePage(ticket, false);
        }
      } else if (item.type === 'Brand') {
        found = (await this.client.read(listBrands({ ...options, query: { q, limit: 10 } }))).data.map(row => ({ id: row.id, name: row.name }));
      } else {
        found = (await this.client.read(searchCommercialProducts({ ...options, query: { q, limit: 10 } }))).data
          .map(row => ({ id: row.id, name: `${row.canonicalName}${row.variant ? ` · ${row.variant}` : ''}` }));
      }
      if (ticket.current()) this.choices.set(found);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error, item.type === 'Store' ? storeSearchContext : {}));
    } finally {
      if (ticket.current()) this.searchBusy.set(false);
    }
  }

  /** Testo che il server rifiuterebbe nella ricerca dei punti vendita: il suggerimento resta accanto al campo. */
  protected storeTooShort(item: ReviewItemView): boolean {
    return item.type === 'Store' && storeSearchText(this.searchText()) === undefined;
  }

  /**
   * «Carica altri punti vendita»: il pulsante resta in pagina (`aria-disabled` durante un caricamento) e tiene il focus; quando le
   * pagine finiscono sparisce e il focus torna al campo di ricerca, solo se questa richiesta è ancora quella attuale.
   */
  protected async searchMoreStores(): Promise<void> {
    if (this.searchBusy()) return;
    const ticket = this.searchRequest.begin();
    this.searchBusy.set(true);
    try {
      const more = await this.storePage(ticket, true);
      if (!ticket.current()) return;
      this.choices.update(current => [...(current ?? []), ...more]);
      if (!this.moreStores()) this.focus(this.reuseSearch);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error, storeSearchContext));
    } finally {
      if (ticket.current()) this.searchBusy.set(false);
    }
  }

  /** Ricerca del server tra i punti vendita dell'insegna (indirizzo, città, CAP o codice), a pagine. */
  private async storePage(ticket: RequestTicket, append: boolean): Promise<Choice[]> {
    const state = this.storeSearch();
    if (!state || (append && !state.next)) return [];
    const { data } = await this.client.search(ticket.signal, headers => searchStores({ ...withTicket(this.client.options(), ticket),
      headers, body: { chainId: state.chainId, q: state.q, limit: storePage, cursor: append ? state.next : null } }));
    if (!ticket.current()) return [];
    this.storeSearch.set({ ...state, next: data.nextCursor });
    this.moreStores.set(!!data.nextCursor);
    return data.items.map(storeChoice);
  }

  /** Un punto vendita di un'insegna nuova (non riusata) non si può cercare: prima va scelta l'insegna esistente. */
  protected needsChain(item: ReviewItemView): boolean {
    return item.type === 'Store' && !this.chainOf(this.payload(item));
  }

  /** Insegna esistente di un punto vendita: l'id indicato dal proponente o l'insegna scelta per riuso nella stessa proposta. */
  private chainOf(p: Payload): string | null {
    if (p.chain?.id) return p.chain.id;
    return p.chain?.key ? this.reuse().get(p.chain.key)?.id ?? null : null;
  }

  /** Dopo un 409: mostra i record esistenti indicati dal server (`candidateIds`) per la voce in conflitto (`key`). */
  private async candidates(bundle: ReviewBundleView, keyed: string | null, ids: readonly string[]): Promise<void> {
    const item = bundle.items.find(row => row.key === keyed);
    if (!item || !ids.length) { this.suggestions.set(new Map()); return; }
    const read = async (id: string): Promise<Choice> => {
      if (item.type === 'RetailChain') return chainChoice((await this.client.read(getRetailChain({ ...this.client.options(), path: { id } }))).data);
      if (item.type === 'RetailerLegalEntity') return legalChoice((await this.client.read(getRetailerLegalEntity({ ...this.client.options(), path: { id } }))).data);
      return storeChoice((await this.client.read(getStore({ ...this.client.options(), path: { id } }))).data);
    };
    // Un candidato sospeso o non verificato non è leggibile: resta fuori, il messaggio rimanda a «Record sospesi».
    const results = await Promise.allSettled(ids.map(read));
    const found = results.flatMap(result => result.status === 'fulfilled' ? [result.value] : []);
    this.suggestions.set(new Map([[item.key, found]]));
  }

  protected conflictItem(bundle: ReviewBundleView, conflict: Conflict): ReviewItemView | null {
    return bundle.items.find(row => row.key === conflict.key) ?? null;
  }

  protected async useExisting(item: ReviewItemView, choice: Choice): Promise<void> {
    await this.run(async () => {
      let version: number | string | null = null;
      if (item.type === 'CommercialProduct') {
        version = (await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      } else if (item.type === 'RetailChain') {
        version = (await this.client.read(getRetailChain({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      } else if (item.type === 'Store') {
        version = (await this.client.read(getStore({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      }
      this.reuse.update(current => new Map(current).set(item.key, { id: choice.id, name: choice.name, version }));
      this.closeSearch();
    });
  }

  protected dropReuse(key: string): void {
    this.reuse.update(current => {
      const next = new Map(current);
      next.delete(key);
      return next;
    });
  }

  protected approve(): Promise<void> {
    const bundle = this.bundle();
    if (!bundle) return Promise.resolve();
    const mappings: ReviewMappingInput[] = [...this.reuse()].map(([key, value]) =>
      ({ key, reuseCanonicalId: value.id, expectedGlobalVersion: value.version }));
    return this.run(async () => {
      try {
        await this.client.mutate(['approve', bundle.id, bundle.version, mappings], undefined,
          headers => approveProposalBundle({ ...this.client.options(), headers, path: { id: bundle.id },
            body: { expectedVersion: bundle.version, mappings: mappings.length ? mappings : null } }));
      } catch (error) {
        // Il record esiste già (o è ambiguo): il curatore sceglie quale riusare, senza che il server indovini.
        if (error instanceof RequestFailed && conflictCodes.has(error.code)) {
          const conflict = { code: error.code, key: error.problem.key ?? null };
          this.conflict.set(conflict);
          await this.candidates(bundle, conflict.key, error.problem.candidateIds ?? []);
          this.focus(this.conflictNotice);
        }
        throw error;
      }
      this.conflict.set(null);
      await this.finish('Proposta approvata: i record sono ora nel catalogo condiviso.');
    });
  }

  protected decide(kind: 'reject' | 'conflict'): Promise<void> {
    const bundle = this.bundle();
    const reason = this.reasonText().trim();
    if (!bundle || !reason) return Promise.resolve();
    return this.run(async () => {
      await this.client.mutate([kind, bundle.id, bundle.version, reason], undefined, headers => {
        const request = { ...this.client.options(), headers, path: { id: bundle.id }, body: { expectedVersion: bundle.version, reason } };
        return kind === 'reject' ? rejectProposalBundle(request) : reportProposalBundleConflict(request);
      });
      await this.finish(kind === 'reject' ? 'Proposta rifiutata.' : 'Proposta segnalata come in conflitto.');
    });
  }

  /**
   * Dopo una decisione (già dentro `run`, quindi con `busy` acceso): la coda si rilegge direttamente, non con {@link loadQueue}
   * che uscirebbe subito. Una rilettura fallita non nasconde l'esito della decisione, che è già salvata.
   */
  private async finish(message: string): Promise<void> {
    this.bundle.set(null);
    this.deciding.set(null);
    this.reasonText.set('');
    this.focus(this.queueHeading);
    this.notice.set(message);
    try { await this.fetchQueue(); }
    catch (error) { this.feedback.set(`Elenco delle proposte non aggiornato: ${explainProblem(error)}`); }
  }

  /** Nome leggibile del record sospeso; l'identificativo resta solo come dato secondario nel modello. */
  protected recordTitle(row: CatalogReviewItemView): string {
    switch (row.entityType) {
      case 'CommercialProduct': return this.directory.name(row.entityId);
      case 'RetailChain': return this.retailers.chainName(row.entityId);
      case 'Store': return this.retailers.storeLabel(row.entityId);
      case 'RetailerLegalEntity': return this.retailers.legalName(row.entityId);
      default: return this.types[row.entityType] ?? 'Record del catalogo';
    }
  }

  protected recordId(row: CatalogReviewItemView): string {
    return row.entityId.slice(0, 8);
  }

  protected resolve(row: CatalogReviewItemView, resolution: 'Reinstate' | 'Deprecate'): Promise<void> {
    return this.run(async () => {
      await this.client.mutate(['resolve', row.id, resolution], undefined,
        headers => resolveCatalogReviewItem({ ...this.client.options(), headers, path: { id: row.id }, body: { resolution } }));
      this.notice.set(resolution === 'Reinstate' ? 'Record ripristinato come verificato.' : 'Record reso obsoleto.');
      try { await this.fetchRecords(); }
      catch (error) { this.feedback.set(`Elenco dei record non aggiornato: ${explainProblem(error)}`); }
    });
  }

  private focus(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender({ write: () => target()?.nativeElement.focus() }, { injector: this.injector });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    try { await work(); }
    catch (error) { this.feedback.set(explainProblem(error)); }
    finally { this.busy.set(false); }
  }
}
