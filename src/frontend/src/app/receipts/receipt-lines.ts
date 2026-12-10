import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, input, output, signal, untracked, viewChild } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import type { ReceiptLineInput, ReceiptLineView } from '../api/generated/types.gen';

/** Riga del modulo della bozza: i valori modificabili più la riga del server da cui viene (assente per una riga nuova). */
export interface EditorLine extends ReceiptLineInput { key: string; source?: ReceiptLineView; }

export type LineField = 'kind' | 'quantity' | 'saleUnit' | 'unitPrice' | 'lineAmount';

/** Stato mostrato nella prima colonna: simbolo più testo, mai solo colore. */
export interface LineState { symbol: '!' | '?' | '+' | '✓' | 'i'; tone: 'warn' | 'unknown' | 'ok' | 'info'; text: string; }

/** Testo comune di chip, stato e titolo del blocco per una riga che attende solo la conferma per i prezzi condivisi. */
export const sharedPriceToConfirm = 'Prezzo condiviso: da confermare';

/** Blocco «Importo da verificare» (o «da confermare per i prezzi condivisi») del dettaglio, con le condizioni della revisione. */
export interface AmountCheck {
  /** true: il controllo di posizione segnala l'importo; false: solo la sospensione della pubblicazione automatica dei prezzi. */
  warn: boolean;
  title: string;
  hint: string;
  /**
   * published: bozza già confermata (serve una rettifica); readonly: bozza non modificabile ora (per esempio in elaborazione);
   * missing: manca l'importo; edited: importo cambiato e non salvato; attest: si può confermare.
   */
  mode: 'published' | 'readonly' | 'missing' | 'edited' | 'attest';
  amount: string;
  /** Prezzo che la conferma renderebbe condiviso, con i valori della riga scelti dal server (`sharedPrice`); null se non disponibile. */
  shared: string | null;
}

export interface LineRelation { kind: 'Discount' | 'QuantityDetail' | 'Article'; label: string; text: string; target: string | null; position: number | null; }

/** Vista di una riga per la tabella: valori e testi calcolati dalla revisione, la tabella non decide nulla. */
export interface LineRow {
  key: string;
  /** Posizione nell'ordine dello scontrino (1…N), stabile anche col filtro attivo. */
  position: number;
  line: EditorLine;
  name: string;
  badge: string | null;
  ai: boolean;
  flagged: boolean;
  state: LineState | null;
  printed: string | null;
  check: AmountCheck | null;
  /** Condivisione automatica sospesa e riga con sconto o altro componente (arrotondamento): il prezzo resta privato, nulla da confermare. */
  adjustmentHeld: boolean;
  anomalies: { index: number; text: string }[];
  notes: string[];
  relations: LineRelation[];
  product: string | null;
  amountText: string;
  unitPriceText: string;
}

export interface LineEdit { key: string; field: LineField; value: string | null; }

type Kinds = ReadonlyArray<readonly [string, string]>;

/**
 * Elenco delle voci della bozza nell'ordine dello scontrino. Su desktop una tabella con celle modificabili sul posto e un dettaglio
 * espandibile per riga; su smartphone un elenco a due righe che apre un foglio dal basso per modificare la voce. Il componente
 * non salva né calcola: segnala ogni modifica e azione alla revisione.
 */
@Component({
  selector: 'receipt-lines',
  imports: [FormsModule, NgTemplateOutlet],
  templateUrl: './receipt-lines.html',
  styleUrls: ['./receipts.css', './receipt-lines.css'],
  host: { '[class.comfortable]': '!compact()' },
})
export class ReceiptLines {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly sheet = viewChild<ElementRef<HTMLDialogElement>>('sheet');
  readonly rows = input.required<LineRow[]>();
  readonly selected = input<string | null>(null);
  readonly expanded = input<ReadonlySet<string>>(new Set());
  readonly mobile = input(false);
  readonly compact = input(true);
  /** Campi non modificabili (bozza non modificabile, operazione in corso o bozza da ricaricare). */
  readonly disabled = input(false);
  /** La conferma dell'importo è bloccata (modifiche da salvare, operazione in corso…). */
  readonly locked = input(false);
  readonly dirty = input(false);
  /** Error and notice of the review, repeated inside the modal sheet (the page behind it is inert, S3). */
  readonly feedback = input('');
  readonly notice = input('');
  readonly kinds = input.required<Kinds>();
  // Output names never shadow native DOM events: `select` (text selection) and `toggle` bubble or reach the host element and
  // would call the parent handler with an Event (review B2).
  readonly lineSelect = output<string>();
  readonly lineHover = output<string | null>();
  readonly lineToggle = output<string>();
  readonly edit = output<LineEdit>();
  readonly describe = output<{ key: string; value: string }>();
  readonly attest = output<string>();
  readonly remove = output<string>();
  readonly anomaly = output<number>();
  readonly photo = output<string>();
  /** Vai a un'altra riga (sconto o articolo collegato): selezione con riga in vista e fuoco. */
  readonly jump = output<string>();
  protected readonly sharedPriceToConfirm = sharedPriceToConfirm;
  protected readonly sheetOpen = signal(false);
  protected readonly sheetRow = computed(() => this.sheetOpen() ? this.rows().find(row => row.key === this.selected()) ?? null : null);
  protected readonly sheetIndex = computed(() => this.rows().findIndex(row => row.key === this.selected()));

  constructor() {
    effect(() => {
      const dialog = this.sheet()?.nativeElement;
      const open = !!this.sheetRow();
      untracked(() => {
        if (!dialog) return;
        if (open && !dialog.open) {
          afterNextRender({ write: () => {
            if (!this.sheetRow() || dialog.open) return;
            dialog.showModal();
            dialog.querySelector<HTMLElement>('h2')?.focus();
          } }, { injector: this.injector });
        } else if (!open && dialog.open) dialog.close();
      });
    });
    // Il foglio è solo per lo smartphone: passando al desktop si chiude, la riga resta selezionata.
    effect(() => { if (!this.mobile()) untracked(() => this.sheetOpen.set(false)); });
  }

  protected kindLabel(kind: string): string { return this.kinds().find(item => item[0] === kind)?.[1] ?? kind; }

  protected setField(row: LineRow, field: LineField, value: string | null): void { this.edit.emit({ key: row.key, field, value }); }

  protected rowFocus(row: LineRow): void { if (this.selected() !== row.key) this.lineSelect.emit(row.key); }

  /** Clic sullo sfondo della riga (non su un campo): seleziona senza spostare il fuoco. */
  protected rowClick(row: LineRow, event: MouseEvent): void {
    if (!(event.target as HTMLElement).closest('input, select, button, textarea')) this.lineSelect.emit(row.key);
  }

  protected openSheet(row: LineRow): void {
    this.lineSelect.emit(row.key);
    this.sheetOpen.set(true);
  }

  protected closeSheet(): void { this.sheetOpen.set(false); }

  protected sheetClosed(): void {
    const key = this.selected();
    this.sheetOpen.set(false);
    if (key) afterNextRender({ write: () => this.focusTarget(key)?.focus({ preventScroll: true }) }, { injector: this.injector });
  }

  protected sheetStep(direction: number): void {
    const next = this.rows()[this.sheetIndex() + direction];
    if (next) this.lineSelect.emit(next.key);
  }

  protected photoFromSheet(key: string): void {
    this.sheetOpen.set(false);
    this.photo.emit(key);
  }

  protected removeFromSheet(key: string): void {
    this.sheetOpen.set(false);
    this.remove.emit(key);
  }

  /** Porta la riga in vista dentro il proprio pannello (non la pagina, se il pannello scorre) e, se richiesto, le dà il fuoco. */
  reveal(key: string, focus: boolean): void {
    afterNextRender({ write: () => {
      // Con la ripetizione dei tasti arriva prima un'altra selezione: la riga superata non va più rivelata.
      if (this.selected() !== key) return;
      const row = this.host.nativeElement.querySelector<HTMLElement>(`[id="line-${key}"]`);
      if (!row) return;
      const detail = this.host.nativeElement.querySelector<HTMLElement>(`[id="line-detail-${key}"]`);
      const behavior: ScrollBehavior = window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
      // Con il dettaglio aperto la riga va in cima, così riga e dettaglio sono interi; altrimenti lo spostamento minimo.
      row.scrollIntoView({ block: detail && !this.inView(detail) ? 'start' : 'nearest', behavior });
      if (focus) this.focusTarget(key)?.focus({ preventScroll: true });
    } }, { injector: this.injector });
  }

  private inView(element: HTMLElement): boolean {
    let scroller = element.parentElement;
    while (scroller && !(/(auto|scroll)/.test(getComputedStyle(scroller).overflowY) && scroller.scrollHeight > scroller.clientHeight)) {
      scroller = scroller.parentElement;
    }
    const bounds = scroller?.getBoundingClientRect() ?? { top: 0, bottom: window.innerHeight };
    const box = element.getBoundingClientRect();
    return box.top >= bounds.top && box.bottom <= bounds.bottom;
  }

  private focusTarget(key: string): HTMLElement | null {
    return this.host.nativeElement.querySelector<HTMLElement>(`[id="line-${key}"] :is(.cell-description, .m-row)`);
  }
}
