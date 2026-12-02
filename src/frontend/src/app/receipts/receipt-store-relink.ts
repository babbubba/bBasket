import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { IonButton } from '@ionic/angular';
import { listReceipts, previewStoreRelink, readRetailerProposalPrefill, relinkPublishedReceiptsToStore } from '../api/generated/sdk.gen';
import type { ReceiptListItem, ReceiptRevisionView, RetailerPrefillView, StoreRelinkPreviewItem, StoreView } from '../api/generated/types.gen';
import { RetailerDirectory } from '../shared/retailer-directory';
import { explainProblem } from '../shared/problems';
import { ReceiptClient, RequestFailed } from './receipt-client';
import { StoreCandidates } from './store-candidates';
import { StorePicker } from './store-picker';
import { StoreProposal } from './store-proposal';
import { storeReason } from './store-text';

type Step = 'idle' | 'choose' | 'preview';
/** `possibleDuplicate` arriva dall'anteprima: mai fusione automatica, solo un avviso. */
type PreviewItem = StoreRelinkPreviewItem & { possibleDuplicate?: boolean | null };

const pageSize = 50;
const maxPages = 6;
const maxOthers = 49;
const pendingReasons: Record<string, string> = {
  ReceiptVoided: 'Lo scontrino è annullato.',
  WorkingDraftOpen: 'Ha una bozza aperta: confermala o annullala prima.',
  NoPublishedRevision: 'Non ha una revisione pubblicata.',
};

function key(text: string | null | undefined): string {
  return (text ?? '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
}

/**
 * Associazione del punto vendita a scontrini già pubblicati: scelta, anteprima di ciò che cambia (solo il punto vendita),
 * eventuale selezione ESPLICITA di altri scontrini con lo stesso esercente stampato, conferma con nuova revisione non economica.
 */
@Component({
  selector: 'receipt-store-relink',
  imports: [IonButton, StoreCandidates, StorePicker, StoreProposal],
  providers: [RetailerDirectory],
  templateUrl: './receipt-store-relink.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class ReceiptStoreRelink {
  private readonly client = inject(ReceiptClient);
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
  protected readonly items = signal<PreviewItem[]>([]);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly stale = signal(false);
  protected readonly pendingReasons = pendingReasons;
  private others: ReceiptListItem[] | null = null;

  protected readonly available = computed(() => this.revision().isCurrent && this.revision().receiptStatus !== 'Voided');
  protected readonly currentStoreId = computed(() => this.revision().header.storeId);
  protected readonly merchant = computed(() => this.revision().header.merchantName);
  protected readonly self = computed(() => this.items().find(item => item.receiptId === this.receiptId()) ?? null);
  protected readonly more = computed(() => this.items().filter(item => item.receiptId !== this.receiptId()));
  protected readonly changes = computed(() => (this.self()?.selectable ? 1 : 0) + this.more().filter(item => this.picked().has(item.receiptId) && item.selectable).length);
  protected readonly candidates = computed(() => this.prefill()?.resolution.candidates ?? []);
  protected readonly reasons = computed(() => (this.prefill()?.resolution.reasons ?? []).map(storeReason));

  constructor() {
    effect(() => {
      const ids = [this.currentStoreId(), this.chosen(), ...this.items().map(item => item.currentStoreId)];
      untracked(() => void this.directory.ensureStores(ids));
    });
    effect(() => {
      const ids = this.candidates().map(item => item.storeId);
      untracked(() => void this.directory.ensureStores(ids));
    });
  }

  protected async open(): Promise<void> {
    this.step.set('choose');
    this.error.set('');
    this.proposing.set(false);
    await this.run(async () => {
      this.prefill.set((await this.client.read(readRetailerProposalPrefill({ ...this.client.options(), query: { receiptId: this.receiptId() } }))).data);
    });
  }

  protected close(): void {
    this.step.set('idle');
    this.items.set([]);
    this.picked.set(new Set());
    this.chosen.set(null);
    this.error.set('');
    this.stale.set(false);
  }

  protected pickStore(store: StoreView): Promise<void> {
    this.directory.remember(store);
    return this.preview(store.id);
  }

  protected async preview(storeId: string): Promise<void> {
    this.chosen.set(storeId);
    this.stale.set(false);
    await this.run(async () => {
      const others = await this.sameMerchant();
      const previous = this.picked();
      const { data } = await this.client.read(previewStoreRelink({ ...this.client.options(),
        query: { storeId, receiptId: [this.receiptId(), ...others.map(item => item.receiptId)] } }));
      this.items.set(data.receipts);
      // Nessuna selezione automatica: restano solo le scelte già fatte dall'utente e ancora selezionabili.
      this.picked.set(new Set(data.receipts.filter(item => item.selectable && previous.has(item.receiptId)).map(item => item.receiptId)));
      this.step.set('preview');
    });
  }

  protected refresh(): Promise<void> {
    return this.preview(this.chosen()!);
  }

  protected back(): void {
    this.step.set('choose');
    this.items.set([]);
    this.error.set('');
    this.stale.set(false);
  }

  protected toggle(id: string, on: boolean): void {
    this.picked.update(current => { const next = new Set(current); if (on) next.add(id); else next.delete(id); return next; });
  }

  protected async confirm(): Promise<void> {
    const storeId = this.chosen();
    const self = this.self();
    if (!storeId || !self?.selectable || this.busy()) return;
    const selections = [self, ...this.more().filter(item => item.selectable && this.picked().has(item.receiptId))]
      .map(item => ({ receiptId: item.receiptId, expectedRevisionId: item.revisionId }));
    this.busy.set(true);
    this.error.set('');
    try {
      // Stessa chiave di idempotenza finché i dati non cambiano: un nuovo invio dopo un errore di rete non duplica le revisioni.
      const { data } = await this.client.mutate(['store-relink', storeId, selections], undefined,
        headers => relinkPublishedReceiptsToStore({ ...this.client.options(), headers, body: { storeId, selections } }));
      this.relinked.emit(data.receipts.filter(item => !item.noOp).length);
    } catch (error) {
      if (error instanceof RequestFailed && (error.status === 412 || error.code === 'stale_revision')) this.stale.set(true);
      this.error.set(explainProblem(error));
    } finally {
      this.busy.set(false);
    }
  }

  /** Altri scontrini pubblicati con lo stesso esercente stampato: sono solo OFFERTI nell'anteprima, mai selezionati da soli. */
  private async sameMerchant(): Promise<ReceiptListItem[]> {
    if (this.others) return this.others;
    const wanted = key(this.merchant());
    const found: ReceiptListItem[] = [];
    if (wanted) {
      let cursor: string | undefined;
      for (let page = 0; page < maxPages && found.length < maxOthers; page++) {
        const { data } = await this.client.read(listReceipts({ ...this.client.options(), query: { limit: pageSize, cursor } }));
        found.push(...data.items.filter(item => item.receiptId !== this.receiptId() && !!item.publishedRevisionId
          && item.status !== 'Voided' && key(item.merchantName) === wanted));
        if (!data.nextCursor) break;
        cursor = data.nextCursor;
      }
    }
    this.others = found.slice(0, maxOthers);
    return this.others;
  }

  protected stateLabel(item: PreviewItem): string {
    if (item.state === 'AlreadyLinked') return 'Già associato a questo punto vendita';
    if (item.state === 'Pending') return `In attesa: ${pendingReasons[item.pendingReason ?? ''] ?? 'richiede una verifica.'}`;
    return 'Da associare';
  }

  private async run(work: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try { await work(); }
    catch (error) {
      if (error instanceof RequestFailed && (error.status === 412 || error.code === 'stale_revision')) this.stale.set(true);
      this.error.set(explainProblem(error));
    }
    finally { this.busy.set(false); }
  }
}
