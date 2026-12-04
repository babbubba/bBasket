import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, input, output, signal, untracked, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { listSpendingReceipts, previewStoreRelink, readRetailerProposalPrefill, relinkPublishedReceiptsToStore } from '../api/generated/sdk.gen';
import type { ReceiptRevisionView, SpendingReceiptsView, RetailerPrefillView, StoreRelinkPreviewItem, StoreView } from '../api/generated/types.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { day } from '../shared/dates';
import { plural } from '../shared/plural';
import { latestRequest, RequestTicket, withTicket } from '../shared/latest-request';
import { explainProblem, type ProblemContext } from '../shared/problems';
import { RetailerDirectory } from '../shared/retailer-directory';
import { relinkPendingReason, storeReason } from '../shared/store-text';
import { StoreCandidates } from './store-candidates';
import { StorePicker } from './store-picker';
import { StoreProposal } from './store-proposal';

type Step = 'idle' | 'choose' | 'preview';

interface Other { receiptId: string; }
interface SameMerchant { key: string; items: Other[]; truncated: boolean; }

const pageSize = 50;
/** L'anteprima accetta al massimo 50 scontrini: questo più 49 altri. */
const maxOthers = 49;
/** Qui una richiesta troppo grande (413) è sempre una selezione di scontrini, non un testo. */
const relinkContext: ProblemContext = { codes: { payload_too_large: 'Selezione troppo grande: riduci il numero di scontrini e riprova.' } };

/**
 * Associazione del punto vendita a scontrini già pubblicati: scelta, anteprima di ciò che cambia (solo il punto vendita),
 * eventuale selezione ESPLICITA di altri scontrini con lo stesso esercente stampato, conferma con nuova revisione non economica.
 * Un possibile duplicato è solo segnalato: nessuna fusione automatica.
 */
@Component({
  selector: 'receipt-store-relink',
  imports: [IonButton, RouterLink, StoreCandidates, StorePicker, StoreProposal],
  providers: [RetailerDirectory],
  templateUrl: './receipt-store-relink.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class ReceiptStoreRelink {
  private readonly client = inject(ApiClient);
  private readonly injector = inject(Injector);
  private readonly request = latestRequest();
  protected readonly directory = inject(RetailerDirectory);
  readonly receiptId = input.required<string>();
  readonly revision = input.required<ReceiptRevisionView>();
  readonly blockedByDraft = input(false);
  readonly curator = input(false);
  /** Numero di scontrini effettivamente aggiornati (0 se erano già associati). */
  readonly relinked = output<number>();

  protected readonly step = signal<Step>('idle');
  protected readonly proposing = signal(false);
  protected readonly prefill = signal<RetailerPrefillView | null>(null);
  protected readonly chosen = signal<string | null>(null);
  protected readonly items = signal<StoreRelinkPreviewItem[]>([]);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly stale = signal(false);
  /** Scontrino che il server ha rifiutato perché di un'altra insegna (422 `store_chain_mismatch`). */
  protected readonly mismatch = signal<string | null>(null);
  protected readonly othersTruncated = signal(false);
  /** Il server non ha accettato la chiave del gruppo: niente elenco degli altri scontrini, solo questo. */
  protected readonly othersUnavailable = signal(false);
  private others: SameMerchant | null = null;
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly stepHeading = viewChild<ElementRef<HTMLElement>>('stepHeading');

  protected readonly available = computed(() => this.revision().isCurrent && this.revision().receiptStatus !== 'Voided');
  protected readonly currentStoreId = computed(() => this.revision().header.storeId);
  protected readonly merchant = computed(() => this.revision().header.merchantName);
  /** Chiave opaca del gruppo «esercente stampato» (handle opaco di 22 caratteri) della revisione: rimandata tale e quale, mai costruita dal client. */
  protected readonly printedKey = computed(() => this.revision().printedKey);
  protected readonly self = computed(() => this.items().find(item => item.receiptId === this.receiptId()) ?? null);
  protected readonly more = computed(() => this.items().filter(item => item.receiptId !== this.receiptId()));
  protected readonly changes = computed(() => (this.self()?.selectable ? 1 : 0) + this.more().filter(item => this.picked().has(item.receiptId) && item.selectable).length);
  protected readonly candidates = computed(() => this.prefill()?.resolution.candidates ?? []);
  protected readonly reasons = computed(() => (this.prefill()?.resolution.reasons ?? []).map(storeReason));
  protected readonly day = day;
  protected readonly plural = plural;

  constructor() {
    // Nuova revisione (dopo un'associazione, una rettifica o un'altra scheda): l'anteprima e gli altri scontrini non valgono più.
    const revisionId = computed(() => this.revision().revisionId);
    effect(() => {
      revisionId();
      untracked(() => this.reset());
    });
    effect(() => {
      const ids = [this.currentStoreId(), this.chosen(), ...this.items().map(item => item.currentStoreId), ...this.candidates().map(item => item.storeId)];
      untracked(() => void this.directory.ensureStores(ids));
    });
  }

  /** Porta il pannello in vista con il focus; con `open` apre subito la scelta del punto vendita (collegamento diretto). */
  reveal(open: boolean): void {
    if (open && this.available() && !this.blockedByDraft() && this.step() === 'idle') void this.open();
    else this.heading()?.nativeElement.focus();
  }

  protected async open(): Promise<void> {
    this.go('choose');
    this.error.set('');
    this.proposing.set(false);
    await this.read(async ticket => {
      const { data } = await this.client.read(readRetailerProposalPrefill({ ...withTicket(this.client.options(), ticket), query: { receiptId: this.receiptId() } }));
      if (ticket.current()) this.prefill.set(data);
    });
  }

  protected close(): void {
    this.reset();
    this.focus(this.heading);
  }

  protected pickStore(store: StoreView): Promise<void> {
    void this.directory.remember(store);
    return this.preview(store.id);
  }

  protected async preview(storeId: string): Promise<void> {
    this.chosen.set(storeId);
    this.stale.set(false);
    this.mismatch.set(null);
    await this.read(async ticket => {
      const others = await this.sameMerchant(ticket);
      if (!ticket.current()) return;
      const previous = this.picked();
      const { data } = await this.client.read(previewStoreRelink({ ...withTicket(this.client.options(), ticket),
        query: { storeId, receiptId: [this.receiptId(), ...others.map(item => item.receiptId)] } }));
      if (!ticket.current()) return;
      this.items.set(data.receipts);
      // Nessuna selezione automatica: restano solo le scelte già fatte dall'utente e ancora selezionabili.
      this.picked.set(new Set(data.receipts.filter(item => item.selectable && previous.has(item.receiptId)).map(item => item.receiptId)));
      if (this.step() !== 'preview') this.go('preview');
    });
  }

  protected refresh(): Promise<void> {
    const storeId = this.chosen();
    return storeId ? this.preview(storeId) : Promise.resolve();
  }

  protected back(): void {
    this.request.cancel();
    this.busy.set(false);
    this.items.set([]);
    this.error.set('');
    this.stale.set(false);
    this.mismatch.set(null);
    this.go('choose');
  }

  protected toggle(id: string, on: boolean): void {
    this.picked.update(current => { const next = new Set(current); if (on) next.add(id); else next.delete(id); return next; });
  }

  protected toggleProposal(): void {
    this.proposing.update(value => !value);
  }

  protected async confirm(): Promise<void> {
    const storeId = this.chosen();
    const self = this.self();
    if (!storeId || !self?.selectable || this.busy()) return;
    const selections = [self, ...this.more().filter(item => item.selectable && this.picked().has(item.receiptId))]
      .flatMap(item => item.revisionId ? [{ receiptId: item.receiptId, expectedRevisionId: item.revisionId }] : []);
    this.request.cancel();
    this.busy.set(true);
    this.error.set('');
    try {
      // Stessa chiave di idempotenza finché i dati non cambiano: un nuovo invio dopo un errore di rete non duplica le revisioni.
      const { data } = await this.client.mutate(['store-relink', storeId, selections], undefined,
        headers => relinkPublishedReceiptsToStore({ ...this.client.options(), headers, body: { storeId, selections } }));
      this.reset();
      this.relinked.emit(data.receipts.filter(item => !item.noOp).length);
    } catch (error) {
      this.failed(error);
    } finally {
      this.busy.set(false);
    }
  }

  protected stateLabel(item: StoreRelinkPreviewItem): string {
    if (item.state === 'AlreadyLinked') return 'Già associato a questo punto vendita';
    if (item.state === 'Pending') return `In attesa: ${relinkPendingReason(item.pendingReason)}`;
    return 'Da associare';
  }

  /** Torna allo stato iniziale e dimentica anteprima e altri scontrini (che dipendono dalla revisione). */
  private reset(): void {
    this.request.cancel();
    this.step.set('idle');
    this.proposing.set(false);
    this.items.set([]);
    this.picked.set(new Set());
    this.chosen.set(null);
    this.error.set('');
    this.stale.set(false);
    this.mismatch.set(null);
    this.busy.set(false);
    this.others = null;
    this.othersTruncated.set(false);
    this.othersUnavailable.set(false);
  }

  /**
   * Altri scontrini pubblicati dello stesso gruppo «esercente stampato» (chiave opaca del server, anche se già associati): sono solo
   * OFFERTI nell'anteprima, mai selezionati da soli. In cache finché la revisione non cambia.
   */
  private async sameMerchant(ticket: RequestTicket): Promise<Other[]> {
    const key = this.printedKey();
    if (!key) return [];
    if (this.others?.key === key) return this.others.items;
    const found: Other[] = [];
    let cursor: string | undefined;
    do {
      let data: SpendingReceiptsView;
      try {
        // `linked=any`: anche gli scontrini del gruppo già associati a un punto vendita (magari quello sbagliato).
        data = (await this.client.read(listSpendingReceipts({ ...withTicket(this.client.options(), ticket),
          query: { printedGroup: key, linked: 'any', limit: pageSize, cursor } }))).data;
      } catch (error) {
        // Chiave non più accettata dal server (422 `invalid_printed_group`): l'associazione di questo scontrino resta possibile,
        // solo senza l'elenco degli altri. Ogni altro errore interrompe l'anteprima.
        if (!(error instanceof RequestFailed) || error.code !== 'invalid_printed_group') throw error;
        if (!ticket.current()) return [];
        this.others = { key, items: [], truncated: false };
        this.othersUnavailable.set(true);
        return [];
      }
      if (!ticket.current()) return [];
      found.push(...data.items.filter(item => item.receiptId !== this.receiptId() && !found.some(other => other.receiptId === item.receiptId)));
      cursor = data.nextCursor ?? undefined;
    } while (cursor && found.length < maxOthers);
    const truncated = found.length > maxOthers || (found.length === maxOthers && !!cursor);
    this.others = { key, items: found.slice(0, maxOthers), truncated };
    this.othersTruncated.set(truncated);
    return this.others.items;
  }

  private async read(work: (ticket: RequestTicket) => Promise<void>): Promise<void> {
    const ticket = this.request.begin();
    this.busy.set(true);
    this.error.set('');
    try { await work(ticket); }
    catch (error) { if (ticket.current()) this.failed(error); }
    finally { if (ticket.current()) this.busy.set(false); }
  }

  private failed(error: unknown): void {
    if (error instanceof RequestFailed && error.code === 'store_chain_mismatch') {
      const receiptId = error.problem.receiptId ?? this.receiptId();
      this.mismatch.set(receiptId);
      this.stale.set(true);
      this.error.set(receiptId === this.receiptId()
        ? 'Questo scontrino appartiene a un’altra insegna rispetto al punto vendita scelto: scegli un punto vendita della stessa insegna.'
        : `Lo scontrino ${this.describeReceipt(receiptId)} appartiene a un’altra insegna rispetto al punto vendita scelto: aggiorna l’anteprima, non sarà più selezionabile.`);
      return;
    }
    if (error instanceof RequestFailed && (error.status === 412 || error.code === 'stale_revision')) this.stale.set(true);
    this.error.set(explainProblem(error, relinkContext));
  }

  private describeReceipt(receiptId: string): string {
    const item = this.items().find(row => row.receiptId === receiptId);
    if (!item) return 'selezionato';
    const date = item.purchaseDate ? day(item.purchaseDate) : null;
    return `«${[item.merchantName || 'esercente non indicato', date].filter(Boolean).join(' del ')}»`;
  }

  private go(step: Step): void {
    this.step.set(step);
    this.focus(this.stepHeading);
  }

  private focus(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender({ write: () => target()?.nativeElement.focus() }, { injector: this.injector });
  }
}
