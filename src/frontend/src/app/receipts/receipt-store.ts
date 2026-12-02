import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { IonButton } from '@ionic/angular';
import { readRetailerProposalPrefill } from '../api/generated/sdk.gen';
import type { ReceiptStoreResolution, RetailerPrefillView, StoreView } from '../api/generated/types.gen';
import { RetailerDirectory } from '../shared/retailer-directory';
import { explainProblem } from '../shared/problems';
import { ReceiptClient } from './receipt-client';
import { StoreCandidates } from './store-candidates';
import { StorePicker } from './store-picker';
import { StoreProposal } from './store-proposal';
import { storeReason } from './store-text';

type Panel = 'search' | 'propose' | null;
type Tone = 'success' | 'warning' | 'info';

/** Punto vendita di una bozza: stato del riconoscimento, candidati con le prove, ricerca e proposta di un nuovo punto vendita. */
@Component({
  selector: 'receipt-store',
  imports: [IonButton, StoreCandidates, StorePicker, StoreProposal],
  providers: [RetailerDirectory],
  templateUrl: './receipt-store.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class ReceiptStore {
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(RetailerDirectory);
  readonly receiptId = input.required<string>();
  readonly draftId = input.required<string>();
  /** Versione della bozza: a ogni cambio il riconoscimento viene riletto. */
  readonly version = input.required<number | string>();
  readonly storeId = input<string | null>(null);
  readonly resolution = input<ReceiptStoreResolution | null | undefined>(null);
  readonly locked = input(false);
  readonly dirty = input(false);
  readonly curator = input(false);
  /** Scelta di un punto vendita verificato: il salvataggio (con ETag) lo esegue lo scontrino. */
  readonly useStore = output<string>();

  protected readonly prefill = signal<RetailerPrefillView | null>(null);
  protected readonly panel = signal<Panel>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly refreshed = signal(false);
  protected readonly current = computed<ReceiptStoreResolution | null>(() => this.prefill()?.resolution ?? this.resolution() ?? null);
  protected readonly candidates = computed(() => this.current()?.candidates ?? []);
  protected readonly printed = computed(() => {
    const printed = this.prefill()?.printed;
    if (!printed) return [];
    const rows: [string, string | null][] = [['Insegna', printed.name], ['Ragione sociale', printed.legalName], ['Partita IVA', printed.vatNumber],
      ['Codice negozio', printed.storeCode], ['Indirizzo', printed.address], ['Città', printed.city], ['CAP', printed.postalCode], ['Paese', printed.country]];
    return rows.filter((row): row is [string, string] => !!row[1]);
  });
  protected readonly status = computed<{ label: string; tone: Tone; text: string }>(() => {
    const resolution = this.current();
    if (this.storeId()) return { label: 'Associato', tone: 'success', text: 'Il punto vendita è associato allo scontrino.' };
    if (resolution?.kind === 'Matched' && resolution.storeId) {
      return { label: 'Riconosciuto', tone: 'info', text: 'Il catalogo riconosce il punto vendita dai dati stampati: usalo per associarlo.' };
    }
    if (this.candidates().length) return { label: 'Da scegliere', tone: 'warning', text: 'Nessuna corrispondenza esatta: scegli tra i candidati oppure cerca o proponi il punto vendita.' };
    if (resolution?.chainId) return { label: 'Insegna riconosciuta, negozio ignoto', tone: 'warning', text: 'L’insegna è nel catalogo ma il punto vendita no: cercalo o proponilo.' };
    return { label: 'Non riconosciuto', tone: 'warning', text: 'Né insegna né punto vendita sono nel catalogo: puoi proporli dai dati stampati.' };
  });
  protected readonly reasons = computed(() => (this.current()?.reasons ?? []).map(storeReason));
  protected readonly matched = computed(() => {
    const resolution = this.current();
    return resolution?.kind === 'Matched' && resolution.storeId && resolution.storeId !== this.storeId() ? resolution.storeId : null;
  });

  constructor() {
    effect(() => {
      const [receiptId, draftId] = [this.receiptId(), this.draftId()];
      this.version();
      untracked(() => void this.load(receiptId, draftId, false));
    });
    effect(() => {
      const ids = [this.storeId(), this.matched(), ...this.candidates().map(item => item.storeId)];
      untracked(() => void this.directory.ensureStores(ids));
    });
  }

  /** Riletture deterministica del riconoscimento (nessuna chiamata AI): usa i dati della bozza salvata e il catalogo attuale. */
  protected async load(receiptId = this.receiptId(), draftId = this.draftId(), manual = true): Promise<void> {
    if (manual && this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.refreshed.set(false);
    try {
      this.prefill.set((await this.client.read(readRetailerProposalPrefill({ ...this.client.options(), query: { receiptId, draftId } }))).data);
      this.refreshed.set(manual);
    } catch (error) {
      this.error.set(`Non riesco a leggere i dati del punto vendita. ${explainProblem(error)}`);
    } finally {
      this.busy.set(false);
    }
  }

  protected toggle(panel: Exclude<Panel, null>): void {
    this.panel.update(current => current === panel ? null : panel);
  }

  protected pick(store: StoreView): void {
    this.directory.remember(store);
    this.useStore.emit(store.id);
  }

  protected sent(): void {
    this.refreshed.set(false);
  }
}
