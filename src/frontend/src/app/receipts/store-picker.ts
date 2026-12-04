import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, input, OnInit, output, signal, untracked, viewChild } from '@angular/core';
import { IonButton } from '@ionic/angular';
import { getRetailChain, listRetailChains, searchStores } from '../api/generated/sdk.gen';
import type { RetailChainView, StoreView } from '../api/generated/types.gen';
import { latestRequest, withTicket } from '../shared/latest-request';
import { explainProblem } from '../shared/problems';
import { describeStore, storeSearchContext, storeSearchHint, storeSearchText } from '../shared/store-text';
import { ApiClient } from '../shared/api-client';

const pageSize = 20;
let pickerCount = 0;

/**
 * Cerca un punto vendita verificato: prima l'insegna (per testo), poi i suoi punti vendita con la ricerca del server
 * (indirizzo, città, CAP o codice), con attesa durante la digitazione, risposte superate scartate e «Carica altri».
 */
@Component({
  selector: 'bb-store-picker',
  imports: [IonButton],
  templateUrl: './store-picker.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class StorePicker implements OnInit {
  private readonly client = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly chainRequest = latestRequest();
  private readonly storeRequest = latestRequest();
  readonly chainId = input<string | null>(null);
  /** Testo iniziale della ricerca dell'insegna (il nome stampato): usato una sola volta, poi il campo è dell'utente. */
  readonly hint = input('');
  readonly disabled = input(false);
  readonly actionLabel = input('Usa questo');
  readonly picked = output<StoreView>();

  protected readonly chain = signal<RetailChainView | null>(null);
  protected readonly chainText = signal('');
  protected readonly chains = signal<RetailChainView[] | null>(null);
  protected readonly chainBusy = signal(false);
  protected readonly stores = signal<StoreView[] | null>(null);
  protected readonly storeText = signal('');
  protected readonly next = signal<string | null>(null);
  protected readonly storeBusy = signal(false);
  protected readonly error = signal('');
  protected readonly describe = describeStore;
  protected readonly storeTooShort = computed(() => storeSearchText(this.storeText()) === undefined);
  protected readonly storeSearchHint = storeSearchHint;
  /** Id del suggerimento sotto il campo: unico per istanza, il selettore può comparire più volte nella stessa pagina. */
  protected readonly storeHintId = `store-hint-${++pickerCount}`;
  private readonly chainInput = viewChild<ElementRef<HTMLInputElement>>('chainInput');
  private readonly storeInput = viewChild<ElementRef<HTMLInputElement>>('storeInput');

  constructor() {
    // Solo l'insegna riconosciuta guida il pannello: il testo digitato non viene mai sovrascritto.
    effect(() => {
      const id = this.chainId();
      untracked(() => { if (id) void this.openChain(id); else this.changeChain(false); });
    });
  }

  ngOnInit(): void {
    this.chainText.set(this.hint());
  }

  protected async searchChains(): Promise<void> {
    const q = this.chainText().trim();
    if (q.length < 2) return;
    const ticket = this.chainRequest.begin();
    this.chainBusy.set(true);
    this.error.set('');
    try {
      const { data } = await this.client.read(listRetailChains({ ...withTicket(this.client.options(), ticket), query: { q, limit: 20 } }));
      if (ticket.current()) this.chains.set(data);
    } catch (error) {
      if (ticket.current()) this.error.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.chainBusy.set(false);
    }
  }

  protected chooseChain(chain: RetailChainView): void {
    this.chain.set(chain);
    this.storeText.set('');
    void this.searchStores(false);
    this.focus(this.storeInput);
  }

  /** Torna alla ricerca dell'insegna: annulla le ricerche in corso, il testo dell'insegna resta quello digitato. */
  protected changeChain(focus = true): void {
    this.chainRequest.cancel();
    this.cancelStores();
    this.chain.set(null);
    this.stores.set(null);
    this.next.set(null);
    this.storeText.set('');
    this.chainBusy.set(false);
    this.error.set('');
    if (focus) this.focus(this.chainInput);
  }

  protected typeStore(value: string): void {
    this.storeText.set(value);
    if (storeSearchText(value) === undefined) {
      // Testo non ancora cercabile: nessuna richiesta, l'elenco precedente non vale più per questo testo.
      this.cancelStores();
      this.stores.set(null);
      this.next.set(null);
      return;
    }
    this.storeBusy.set(true);
    this.storeRequest.debounce(() => void this.searchStores(false));
  }

  /**
   * «Carica altri punti vendita»: il pulsante resta in pagina (`aria-disabled` durante un caricamento) e tiene il focus; quando le
   * pagine finiscono sparisce e il focus torna al campo di ricerca, solo se questa richiesta è ancora quella attuale.
   */
  protected async moreStores(): Promise<void> {
    if (this.storeBusy() || this.disabled()) return;
    if (await this.searchStores(true) && !this.next()) this.focus(this.storeInput);
  }

  /** `true` se la risposta è stata applicata (richiesta ancora attuale e riuscita). */
  protected async searchStores(append: boolean): Promise<boolean> {
    const chain = this.chain();
    const cursor = append ? this.next() : null;
    const q = storeSearchText(this.storeText());
    if (!chain || (append && !cursor) || q === undefined) return false;
    const ticket = this.storeRequest.begin();
    this.storeBusy.set(true);
    this.error.set('');
    try {
      const { data } = await this.client.search(ticket.signal, headers => searchStores({ ...withTicket(this.client.options(), ticket),
        headers, body: { chainId: chain.id, q, limit: pageSize, cursor } }));
      if (!ticket.current()) return false;
      this.stores.update(current => append && current ? [...current, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      return true;
    } catch (error) {
      if (ticket.current()) this.error.set(explainProblem(error, storeSearchContext));
      return false;
    } finally {
      if (ticket.current()) this.storeBusy.set(false);
    }
  }

  /**
   * Annulla la ricerca dei punti vendita in volo o in attesa e rilascia il suo indicatore: la richiesta annullata non è più
   * corrente e non lo spegnerebbe da sola.
   */
  private cancelStores(): void {
    this.storeRequest.cancel();
    this.storeBusy.set(false);
  }

  private async openChain(id: string): Promise<void> {
    this.cancelStores();
    const ticket = this.chainRequest.begin();
    this.chainBusy.set(true);
    this.error.set('');
    try {
      const { data } = await this.client.read(getRetailChain({ ...withTicket(this.client.options(), ticket), path: { id } }));
      if (!ticket.current()) return;
      this.chain.set(data);
      this.storeText.set('');
      await this.searchStores(false);
    } catch (error) {
      if (ticket.current()) this.error.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.chainBusy.set(false);
    }
  }

  private focus(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender({ write: () => target()?.nativeElement.focus() }, { injector: this.injector });
  }
}
