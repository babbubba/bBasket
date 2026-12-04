import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, model, output, signal, untracked, viewChild } from '@angular/core';
import { getRetailChain, getStore, searchRetailChains, searchStores } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { latestRequest, withTicket } from '../shared/latest-request';
import { describeStore } from '../shared/store-text';

const pageSize = 100;

/**
 * Etichetta di un filtro applicato letta dal catalogo: vale solo per l'id per cui è stata chiesta. Restano valide solo le letture
 * riuscite e i 404; dopo un altro errore (`retry`) la lettura si ripete al prossimo cambio del filtro.
 */
interface AppliedLabel { readonly id: string; readonly text: string; readonly retry?: boolean; }

/**
 * Filtro insegna e punto vendita verificati del catalogo: due campi che si inseriscono nella griglia dei filtri della pagina.
 * L'insegna può arrivare dal genitore (filtri dell'indirizzo) o dall'utente: in entrambi i casi si caricano i suoi punti vendita.
 * Insegne e punti vendita arrivano a pagine dal server («Carica altre…»); un filtro applicato che non compare fra quelli
 * caricati resta visibile come filtro applicato, con il nome letto dal catalogo e «Rimuovi».
 */
@Component({
  selector: 'bb-retailer-filter',
  template: `
    @if (chainOutside(); as applied) {
      <div class="field applied">
        <span>Insegna</span>
        <p class="applied-value">
          <strong>{{ applied.text }}</strong>
          <button class="btn btn-tertiary" type="button" [attr.aria-label]="'Rimuovi il filtro insegna ' + applied.text"
            (click)="removeChain()">Rimuovi</button>
        </p>
      </div>
    } @else {
      <label class="field">Insegna
        <select #chain [value]="chainId()" (change)="changeChain(chain.value)">
          <option value="">Tutte le insegne</option>
          @for (row of chains(); track row.id) { <option [value]="row.id" [selected]="row.id === chainId()">{{ row.canonicalName }}</option> }
        </select>
      </label>
    }
    @if (chainId()) {
      @if (storeOutside(); as applied) {
        <div class="field applied">
          <span>Punto vendita</span>
          <p class="applied-value">
            <strong>{{ applied.text }}</strong>
            <button class="btn btn-tertiary" type="button" [attr.aria-label]="'Rimuovi il filtro punto vendita ' + applied.text"
              (click)="removeStore()">Rimuovi</button>
          </p>
        </div>
      } @else {
        <label class="field">Punto vendita
          <select #store [value]="storeId()" (change)="storeId.set(store.value)">
            <option value="">Tutti i punti vendita dell’insegna</option>
            @for (row of stores(); track row.id) { <option [value]="row.id" [selected]="row.id === storeId()">{{ describeStore(row) }}</option> }
          </select>
        </label>
      }
    }
    @if (showMoreChains() || showMoreStores()) {
      <!-- Riga intera della griglia: i campi della riga restano allineati e su mobile i pulsanti hanno tutta la larghezza. -->
      <div class="more-row">
        @if (showMoreChains()) {
          <button class="btn btn-tertiary" type="button" [attr.aria-disabled]="chainBusy() || null" (click)="moreChains()">
            {{ chainBusy() ? 'Caricamento…' : 'Carica altre insegne' }}</button>
        }
        @if (showMoreStores()) {
          <button class="btn btn-tertiary" type="button" [attr.aria-disabled]="storeBusy() || null" (click)="moreStores()">
            {{ storeBusy() ? 'Caricamento…' : 'Carica altri punti vendita' }}</button>
        }
      </div>
    }
    @if (chainError()) { <p class="retailer-note" role="alert">{{ chainError() }}</p> }
    @if (storeError()) { <p class="retailer-note" role="alert">{{ storeError() }}</p> }
  `,
  styles: `
    :host { display: contents; }
    .field { margin: 0; min-width: 0; font-weight: 600; }
    .field select { font-weight: 400; min-width: 0; }
    .applied { display: grid; gap: var(--space-1); }
    .applied-value { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); margin: 0; font-weight: 400; overflow-wrap: anywhere; }
    .more-row { grid-column: 1 / -1; display: flex; flex-wrap: wrap; gap: var(--space-2); }
    .retailer-note { grid-column: 1 / -1; margin: 0; }
    @media (max-width: 47.99rem) { .more-row .btn { flex: 1 1 100%; } }
  `,
})export class RetailerFilter {
  private readonly client = inject(ApiClient);
  private readonly session = inject(Session);
  private readonly injector = inject(Injector);
  private readonly chainRequests = latestRequest();
  private readonly storeRequests = latestRequest();
  private readonly chainLabelRequest = latestRequest();
  private readonly storeLabelRequest = latestRequest();
  readonly chainId = model('');
  readonly storeId = model('');
  /** «Rimuovi» sul filtro applicato: come il filtro formato, il genitore lo toglie subito dai risultati. */
  readonly chainRemoved = output<void>();
  readonly storeRemoved = output<void>();
  protected readonly chains = signal<RetailChainView[]>([]);
  protected readonly chainNext = signal<string | null>(null);
  protected readonly chainBusy = signal(false);
  /** Prima pagina delle insegne conclusa (anche con errore): da qui un'insegna applicata e assente si mostra a parte. */
  private readonly chainsSettled = signal(false);
  protected readonly stores = signal<StoreView[]>([]);
  protected readonly storeNext = signal<string | null>(null);
  protected readonly storeBusy = signal(false);
  private readonly storesSettled = signal(false);
  protected readonly chainError = signal('');
  protected readonly storeError = signal('');
  private readonly chainLabel = signal<AppliedLabel | null>(null);
  private readonly storeLabel = signal<AppliedLabel | null>(null);
  protected readonly describeStore = describeStore;
  private readonly chainSelect = viewChild<ElementRef<HTMLSelectElement>>('chain');
  private readonly storeSelect = viewChild<ElementRef<HTMLSelectElement>>('store');

  /** Insegna applicata che non compare fra le pagine caricate (o che non si sono potute caricare). */
  private readonly chainMissing = computed(() => {
    const id = this.chainId();
    return id && this.chainsSettled() && !this.chains().some(row => row.id === id) ? id : '';
  });
  private readonly storeMissing = computed(() => {
    const id = this.storeId();
    return id && this.chainId() && this.storesSettled() && !this.stores().some(row => row.id === id) ? id : '';
  });
  protected readonly chainOutside = computed(() => outside(this.chainMissing(), this.chainLabel(), 'Lettura dell’insegna applicata…'));
  protected readonly storeOutside = computed(() => outside(this.storeMissing(), this.storeLabel(), 'Lettura del punto vendita applicato…'));
  protected readonly showMoreChains = computed(() => !!this.chainNext() && !this.chainOutside());
  protected readonly showMoreStores = computed(() => !!this.chainId() && !!this.storeNext() && !this.storeOutside());

  constructor() {
    effect(() => {
      const owner = this.session.principal()?.workspaceId;
      untracked(() => {
        if (owner) void this.loadChains(false);
        else {
          this.chainRequests.cancel();
          this.chainBusy.set(false);
        }
      });
    });
    effect(() => {
      const chainId = this.chainId();
      untracked(() => void this.loadStores(chainId, false));
    });
    effect(() => {
      const id = this.chainMissing();
      untracked(() => void this.labelChain(id));
    });
    effect(() => {
      const id = this.storeMissing();
      untracked(() => void this.labelStore(id));
    });
  }

  /** Scelta dell'utente: un'altra insegna azzera il punto vendita. */
  protected changeChain(chainId: string): void {
    this.chainId.set(chainId);
    this.storeId.set('');
  }

  protected removeChain(): void {
    this.changeChain('');
    this.chainRemoved.emit();
    this.focus(this.chainSelect);
  }

  protected removeStore(): void {
    this.storeId.set('');
    this.storeRemoved.emit();
    this.focus(this.storeSelect);
  }

  /**
   * «Carica altre…»: il pulsante resta in pagina (`aria-disabled` durante un caricamento) e tiene il focus; sparisce quando le
   * pagine finiscono e il focus va sulla select, solo se questa richiesta è ancora quella attuale.
   */
  protected async moreChains(): Promise<void> {
    if (this.chainBusy()) return;
    if (await this.loadChains(true) && !this.chainNext()) this.focus(this.chainSelect);
  }

  protected async moreStores(): Promise<void> {
    if (this.storeBusy()) return;
    if (await this.loadStores(this.chainId(), true) && !this.storeNext()) this.focus(this.storeSelect);
  }

  /**
   * Pagine dei punti vendita verificati dell'insegna (ricerca del server senza testo, con cursore). `true` se la risposta è stata
   * applicata (richiesta ancora attuale e riuscita).
   */
  private async loadStores(chainId: string, append: boolean): Promise<boolean> {
    const cursor = append ? this.storeNext() : null;
    if (append && (!cursor || this.storeBusy())) return false;
    this.storeError.set('');
    if (!append) {
      this.stores.set([]);
      this.storeNext.set(null);
      this.storesSettled.set(false);
    }
    if (!chainId) {
      this.storeRequests.cancel();
      this.storeBusy.set(false);
      return false;
    }
    const ticket = this.storeRequests.begin();
    this.storeBusy.set(true);
    try {
      const { data } = await this.client.search(ticket.signal, headers => searchStores({
        ...withTicket(this.client.options(), ticket), headers, body: { chainId, limit: pageSize, cursor } }));
      if (!ticket.current()) return false;
      this.stores.update(current => append ? [...current, ...data.items] : data.items);
      this.storeNext.set(data.nextCursor);
      return true;
    } catch (error) {
      if (ticket.current()) this.storeError.set('Punti vendita non disponibili: ' + explainProblem(error));
      return false;
    } finally {
      if (ticket.current()) {
        this.storeBusy.set(false);
        this.storesSettled.set(true);
      }
    }
  }

  private async loadChains(append: boolean): Promise<boolean> {
    const cursor = append ? this.chainNext() : null;
    if (append && (!cursor || this.chainBusy())) return false;
    const ticket = this.chainRequests.begin();
    this.chainBusy.set(true);
    this.chainError.set('');
    try {
      const { data } = await this.client.search(ticket.signal, headers => searchRetailChains({
        ...withTicket(this.client.options(), ticket), headers, body: { limit: pageSize, cursor } }));
      if (!ticket.current()) return false;
      this.chains.update(current => append ? [...current, ...data.items] : data.items);
      this.chainNext.set(data.nextCursor);
      return true;
    } catch (error) {
      if (ticket.current()) this.chainError.set('Insegne non disponibili: ' + explainProblem(error));
      return false;
    } finally {
      if (ticket.current()) {
        this.chainBusy.set(false);
        this.chainsSettled.set(true);
      }
    }
  }

  private async labelChain(id: string): Promise<void> {
    if (!id) {
      this.chainLabelRequest.cancel();
      return;
    }
    if (settled(this.chainLabel(), id)) return;
    const ticket = this.chainLabelRequest.begin();
    try {
      const { data } = await this.client.read(getRetailChain({ ...withTicket(this.client.options(), ticket), path: { id } }));
      if (ticket.current()) this.chainLabel.set({ id, text: data.canonicalName });
    } catch (error) {
      if (ticket.current()) this.chainLabel.set(unavailable(id, error, 'Insegna non più presente nel catalogo', 'Insegna applicata'));
    }
  }

  private async labelStore(id: string): Promise<void> {
    if (!id) {
      this.storeLabelRequest.cancel();
      return;
    }
    if (settled(this.storeLabel(), id)) return;
    const ticket = this.storeLabelRequest.begin();
    try {
      const { data } = await this.client.read(getStore({ ...withTicket(this.client.options(), ticket), path: { id } }));
      if (ticket.current()) this.storeLabel.set({ id, text: describeStore(data) });
    } catch (error) {
      if (ticket.current()) this.storeLabel.set(unavailable(id, error, 'Punto vendita non più presente nel catalogo', 'Punto vendita applicato'));
    }
  }

  private focus(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender({ write: () => target()?.nativeElement.focus() }, { injector: this.injector });
  }
}

function outside(id: string, label: AppliedLabel | null, loading: string): { text: string } | null {
  return id ? { text: label?.id === id ? label.text : loading } : null;
}

function settled(label: AppliedLabel | null, id: string): boolean {
  return label?.id === id && !label.retry;
}

/**
 * Nome non leggibile: il filtro resta applicato e si può rimuovere, senza fingere un nome. Testo breve (finisce anche
 * nell'`aria-label` di «Rimuovi»); solo il 404 è definitivo.
 */
function unavailable(id: string, error: unknown, gone: string, applied: string): AppliedLabel {
  return error instanceof RequestFailed && error.status === 404 ? { id, text: gone } : { id, text: `${applied} (nome non disponibile)`, retry: true };
}
