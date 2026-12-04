import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import {
  addRetailChainAlias, getRetailChain, getRetailerLegalEntity, getStore, listRetailChains, listRetailerLegalEntities, removeRetailChainAlias,
  searchStores, updateStore,
} from '../api/generated/sdk.gen';
import type { RetailChainView, RetailerLegalEntityView, StoreEditInput, StoreView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { latestRequest, withTicket } from '../shared/latest-request';
import { explainProblem } from '../shared/problems';
import { describeStore, retailerFieldRules, storeSearchContext, storeSearchHint, storeSearchText } from '../shared/store-text';

interface Versioned<T> { data: T; etag: string; }
/** Punto vendita in modifica: la società scelta (anche nessuna) e, dopo un 412, la versione attuale riletta dal server. */
interface Editing { store: Versioned<StoreView>; legal: RetailerLegalEntityView | null; latest: Versioned<StoreView> | null; }

const pageSize = 20;

function stale(error: unknown): boolean {
  return error instanceof RequestFailed && (error.status === 412 || error.code === 'stale_version');
}

/**
 * Gestione curatore delle insegne (alias) e dei punti vendita (modifica con If-Match, società della stessa nazione; l'insegna non
 * cambia): ogni scrittura è auditata dal server. I punti vendita si cercano sul server, a pagine.
 */
@Component({
  selector: 'bb-retailer-admin',
  providers: [ApiClient],
  templateUrl: './retailer-admin.html',
  styleUrls: ['../catalog/catalog-ui.css'],
  styles: [`
    .legal-field { grid-column: 1 / -1; min-inline-size: 0; margin: 0; padding: var(--space-3) var(--space-4);
      border: 1px solid var(--color-border); border-radius: var(--radius-sm); }
    .legal-field legend { padding-inline: var(--space-2); font-weight: 650; }
    .cat-form > p { grid-column: 1 / -1; margin: 0; }
    .feature-inset > h4:first-child { margin-block-start: 0; }
  `],
})
export class RetailerAdmin {
  private readonly session = inject(Session);
  private readonly client = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly chainRequest = latestRequest();
  private readonly storeRequest = latestRequest();
  private readonly legalRequest = latestRequest();
  protected readonly query = signal('');
  protected readonly chains = signal<RetailChainView[] | null>(null);
  protected readonly chainsBusy = signal(false);
  protected readonly chain = signal<Versioned<RetailChainView> | null>(null);
  protected readonly stores = signal<StoreView[] | null>(null);
  protected readonly storeFilter = signal('');
  protected readonly storesNext = signal<string | null>(null);
  protected readonly storesBusy = signal(false);
  protected readonly editing = signal<Editing | null>(null);
  protected readonly legalQuery = signal('');
  protected readonly legalResults = signal<RetailerLegalEntityView[] | null>(null);
  protected readonly legalBusy = signal(false);
  protected readonly alias = signal('');
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly describe = describeStore;
  protected readonly rules = computed(() => retailerFieldRules(this.editing()?.store.data.country));
  protected readonly storeTooShort = computed(() => storeSearchText(this.storeFilter()) === undefined);
  protected readonly storeSearchHint = storeSearchHint;
  private readonly chainsHeading = viewChild<ElementRef<HTMLElement>>('chainsHeading');
  private readonly chainHeading = viewChild<ElementRef<HTMLElement>>('chainHeading');
  private readonly editHeading = viewChild<ElementRef<HTMLElement>>('editHeading');
  private readonly staleNotice = viewChild<ElementRef<HTMLElement>>('staleNotice');
  private readonly storeFilterInput = viewChild<ElementRef<HTMLInputElement>>('storeFilterInput');

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.search());
    });
  }

  protected async search(): Promise<void> {
    const ticket = this.chainRequest.begin();
    this.chainsBusy.set(true);
    this.feedback.set('');
    try {
      const q = this.query().trim() || undefined;
      const { data } = await this.client.read(listRetailChains({ ...withTicket(this.client.options(), ticket), query: { q, limit: 50 } }));
      if (ticket.current()) this.chains.set(data);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.chainsBusy.set(false);
    }
  }

  protected openChain(id: string): Promise<void> {
    return this.run(async () => {
      const chain = await this.client.read(getRetailChain({ ...this.client.options(), path: { id } }));
      this.chain.set({ data: chain.data, etag: chain.etag });
      this.editing.set(null);
      this.alias.set('');
      this.storeFilter.set('');
      this.focus(this.chainHeading);
      void this.searchStores(false);
    });
  }

  protected closeChain(): void {
    this.storeRequest.cancel();
    this.resetLegalSearch();
    this.chain.set(null);
    this.editing.set(null);
    this.stores.set(null);
    this.storesNext.set(null);
    this.storesBusy.set(false);
    this.focus(this.chainsHeading);
  }

  protected filterStores(value: string): void {
    this.storeFilter.set(value);
    if (storeSearchText(value) === undefined) {
      // Testo non ancora cercabile: nessuna richiesta, l'elenco precedente non vale più per questo testo.
      this.storeRequest.cancel();
      this.storesBusy.set(false);
      this.stores.set(null);
      this.storesNext.set(null);
      return;
    }
    this.storesBusy.set(true);
    this.storeRequest.debounce(() => void this.searchStores(false));
  }

  /**
   * «Carica altri punti vendita»: il pulsante resta in pagina (`aria-disabled` durante un caricamento) e tiene il focus; quando le
   * pagine finiscono sparisce e il focus torna al campo di ricerca, solo se questa richiesta è ancora quella attuale.
   */
  protected async moreStores(): Promise<void> {
    if (this.storesBusy()) return;
    if (await this.searchStores(true) && !this.storesNext()) this.focus(this.storeFilterInput);
  }

  /** `true` se la risposta è stata applicata (richiesta ancora attuale e riuscita). */
  private async searchStores(append: boolean): Promise<boolean> {
    const chain = this.chain();
    const cursor = append ? this.storesNext() : null;
    const q = storeSearchText(this.storeFilter());
    if (!chain || (append && !cursor) || q === undefined) return false;
    const ticket = this.storeRequest.begin();
    this.storesBusy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.search(ticket.signal, headers => searchStores({ ...withTicket(this.client.options(), ticket),
        headers, body: { chainId: chain.data.id, q, limit: pageSize, cursor } }));
      if (!ticket.current()) return false;
      this.stores.update(current => append && current ? [...current, ...data.items] : data.items);
      this.storesNext.set(data.nextCursor);
      return true;
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error, storeSearchContext));
      return false;
    } finally {
      if (ticket.current()) this.storesBusy.set(false);
    }
  }

  protected addAlias(): Promise<void> {
    const chain = this.chain();
    const alias = this.alias().trim();
    if (!chain || !alias) return Promise.resolve();
    return this.run(async () => {
      try {
        const result = await this.client.versioned(['alias-add', chain.data.id, chain.etag, alias], chain.etag, headers => addRetailChainAlias({
          ...this.client.options(), headers, path: { id: chain.data.id }, body: { alias } }));
        this.chain.set({ data: result.data, etag: result.etag });
        this.alias.set('');
        this.notice.set('Alias aggiunto.');
      } catch (error) {
        if (!stale(error)) throw error;
        await this.reloadChain(chain.data.id);
      }
    });
  }

  protected removeAlias(alias: string): Promise<void> {
    const chain = this.chain();
    if (!chain) return Promise.resolve();
    return this.run(async () => {
      try {
        const result = await this.client.versioned(['alias-remove', chain.data.id, chain.etag, alias], chain.etag, headers => removeRetailChainAlias({
          ...this.client.options(), headers, path: { id: chain.data.id }, query: { alias } }));
        this.chain.set({ data: result.data, etag: result.etag });
        this.notice.set('Alias rimosso.');
      } catch (error) {
        if (!stale(error)) throw error;
        await this.reloadChain(chain.data.id);
      }
    });
  }

  /** Su 412 l'insegna è cambiata altrove: si rilegge (alias e versione attuali); il testo dell'alias digitato resta. */
  private async reloadChain(id: string): Promise<void> {
    const fresh = await this.client.read(getRetailChain({ ...this.client.options(), path: { id } }));
    this.chain.set({ data: fresh.data, etag: fresh.etag });
    this.feedback.set('L’insegna era stata modificata nel frattempo: ho ricaricato gli alias attuali. Controlla e riprova.');
  }

  protected editStore(id: string): Promise<void> {
    return this.run(async () => {
      const store = await this.client.read(getStore({ ...this.client.options(), path: { id } }));
      const legal = await this.legalEntity(store.data.legalEntityId);
      this.resetLegalSearch();
      this.editing.set({ store: { data: store.data, etag: store.etag }, legal, latest: null });
      this.focus(this.editHeading);
    });
  }

  protected cancelEdit(): void {
    this.resetLegalSearch();
    this.editing.set(null);
  }

  private resetLegalSearch(): void {
    this.legalRequest.cancel();
    this.legalBusy.set(false);
    this.legalQuery.set('');
    this.legalResults.set(null);
  }

  /** Dopo un 412: sostituisce il modulo con la versione attuale del punto vendita (le modifiche non salvate vanno riapplicate). */
  protected async reloadStore(): Promise<void> {
    const current = this.editing();
    const latest = current?.latest;
    if (!current || !latest) return;
    await this.run(async () => {
      const legal = await this.legalEntity(latest.data.legalEntityId);
      this.editing.set({ store: latest, legal, latest: null });
      this.stores.update(rows => rows?.map(row => row.id === latest.data.id ? latest.data : row) ?? rows);
      this.notice.set('Dati del punto vendita ricaricati: riapplica le modifiche e salva.');
      this.focus(this.editHeading);
    });
  }

  protected async searchLegal(): Promise<void> {
    const current = this.editing();
    const q = this.legalQuery().trim();
    if (!current || !q) return;
    const ticket = this.legalRequest.begin();
    this.legalBusy.set(true);
    try {
      const { data } = await this.client.read(listRetailerLegalEntities({ ...withTicket(this.client.options(), ticket),
        query: { q, country: current.store.data.country, limit: 10 } }));
      if (ticket.current()) this.legalResults.set(data);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.legalBusy.set(false);
    }
  }

  protected chooseLegal(legal: RetailerLegalEntityView | null): void {
    this.editing.update(current => current ? { ...current, legal } : current);
    this.resetLegalSearch();
  }

  protected saveStore(form: HTMLFormElement): Promise<void> {
    const current = this.editing();
    if (!current || current.latest) return Promise.resolve();
    const values = new FormData(form);
    const value = (name: string) => String(values.get(name) ?? '').trim() || null;
    const store = current.store;
    const body: StoreEditInput = { legalEntityId: current.legal?.id ?? null, storeCode: value('storeCode'), address: value('address'),
      city: value('city'), postalCode: value('postalCode'), timeZone: value('timeZone') };
    return this.run(async () => {
      try {
        const result = await this.client.versioned(['store-edit', store.data.id, store.etag, body], store.etag, headers => updateStore({
          ...this.client.options(), headers, path: { id: store.data.id }, body }));
        this.stores.update(rows => rows?.map(row => row.id === result.data.id ? result.data : row) ?? rows);
        this.editing.set(null);
        this.notice.set('Punto vendita aggiornato. I prezzi e il riconoscimento useranno i nuovi dati.');
        this.focus(this.chainHeading);
      } catch (error) {
        if (!stale(error)) throw error;
        // Modificato da un altro curatore: si rilegge la versione attuale e si offre «Ricarica», senza perdere subito il modulo.
        const fresh = await this.client.read(getStore({ ...this.client.options(), path: { id: store.data.id } }));
        this.editing.update(editing => editing ? { ...editing, latest: { data: fresh.data, etag: fresh.etag } } : editing);
        this.focus(this.staleNotice);
      }
    });
  }

  /** Società attuale del punto vendita. Se non è leggibile (per esempio sospesa) l'id resta: salvare non la toglie di nascosto. */
  private async legalEntity(id: string | null): Promise<RetailerLegalEntityView | null> {
    if (!id) return null;
    try {
      return (await this.client.read(getRetailerLegalEntity({ ...this.client.options(), path: { id } }))).data;
    } catch (error) {
      if (!(error instanceof RequestFailed) || error.status !== 404) throw error;
      return { id, legalName: 'Società non disponibile (forse sospesa)', country: '', vatNumber: null };
    }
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
