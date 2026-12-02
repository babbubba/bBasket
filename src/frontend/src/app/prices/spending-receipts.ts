import { DatePipe } from '@angular/common';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { listSpendingReceipts } from '../api/generated/sdk.gen';
import type { ListSpendingReceiptsData, SpendingReceiptView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { StatusBadge } from '../shared/ui/status-badge';
import { price } from './price-display';
import { explainPriceProblem } from './price-text';

type Filters = NonNullable<ListSpendingReceiptsData['query']>;

/** Elenco degli scontrini di un gruppo di «La mia spesa», con il collegamento allo scontrino e, se possibile, all'associazione del punto vendita. */
@Component({
  selector: 'bb-spending-receipts',
  imports: [DatePipe, RouterLink, StatusBadge],
  template: `
    @if (busy() && !rows().length) { <p class="muted" role="status">Caricamento degli scontrini…</p> }
    @if (feedback()) {
      <p class="sr-feedback" role="alert">{{ feedback() }} <button class="btn btn-tertiary" type="button" (click)="load()">Riprova</button></p>
    }
    @if (loaded() && !rows().length && !feedback()) { <p class="muted">Nessuno scontrino in questo gruppo.</p> }
    @if (rows().length) {
      <ul class="sr-list">
        @for (row of rows(); track row.receiptId) {
          <li>
            <div class="sr-main">
              <strong class="tabular">{{ row.purchaseDate | date:'dd/MM/yyyy' }}</strong>
              <strong class="tabular">{{ price(row.declaredDue, row.currency) }}</strong>
            </div>
            <p class="sr-meta">
              @if (row.reconciliationStatus === 'Discrepancy') { <bb-status-badge tone="warning" label="Quadratura da verificare" /> }
              @if (row.identity === 'Verified') {
                {{ [row.chainName, row.storeAddress, row.storeCity].filter(present).join(' · ') }}
              } @else if (row.printedMerchant) {
                <bb-status-badge label="Non verificato" /> Stampato: {{ row.printedMerchant }}@if (row.printedAddress) { · {{ row.printedAddress }} }
              } @else {
                <bb-status-badge label="Ignoto" /> Nessun punto vendita stampato
              }
            </p>
            <div class="sr-actions">
              <a class="price-link" routerLink="/" [queryParams]="{ scontrino: row.receiptId }">
                {{ row.identity !== 'Verified' && row.storeLink.possible ? 'Apri e associa il punto vendita' : 'Apri scontrino' }}
              </a>
              @if (row.identity !== 'Verified' && !row.storeLink.possible) {
                <span class="sr-meta">
                  {{ row.storeLink.blockedReason === 'WorkingDraftOpen'
                    ? 'Ha una bozza aperta: il punto vendita si cambia nella bozza.' : 'Il punto vendita non può essere associato ora.' }}
                </span>
              }
            </div>
          </li>
        }
      </ul>
      @if (next()) {
        <button class="btn btn-secondary" type="button" [disabled]="busy()" (click)="load(true)">Carica altri scontrini</button>
      }
    }
  `,
  styles: `
    :host { display: block; min-width: 0; margin-block-start: var(--space-3); padding: var(--space-3); border-radius: var(--radius-sm); background: var(--color-surface-subtle); }
    .sr-list { list-style: none; margin: 0 0 var(--space-3); padding: 0; }
    .sr-list > li { padding-block: var(--space-2); border-block-start: 1px solid var(--color-border); overflow-wrap: anywhere; }
    .sr-list > li:first-child { border-block-start: 0; }
    .sr-main { display: flex; flex-wrap: wrap; justify-content: space-between; gap: var(--space-1) var(--space-4); }
    .sr-meta { margin: var(--space-1) 0 0; color: var(--color-text-secondary); font-size: var(--fs-meta); line-height: 1.4; }
    p.sr-meta { margin-block: var(--space-1) 0; }
    .sr-actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-1) var(--space-3); }
    .sr-feedback { margin: 0; }
    .tabular { font-variant-numeric: tabular-nums; }
    .price-link { display: inline-flex; align-items: center; min-height: var(--control-height); color: var(--color-action); font-weight: 600; text-decoration: underline; text-underline-offset: 3px; }
  `,
})
export class SpendingReceipts {
  private readonly client = inject(ReceiptClient);
  /** Gli stessi from/to/currency del riepilogo, più un solo selettore di gruppo. */
  readonly filters = input.required<Filters>();
  protected readonly rows = signal<SpendingReceiptView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly feedback = signal('');
  protected readonly price = price;
  protected readonly present = (value: string | null): value is string => !!value;

  constructor() {
    effect(() => {
      this.filters();
      untracked(() => {
        this.rows.set([]);
        this.next.set(null);
        this.loaded.set(false);
        void this.load();
      });
    });
  }

  protected async load(append = false): Promise<void> {
    if (this.busy()) return;
    const cursor = append ? this.next() ?? undefined : undefined;
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listSpendingReceipts({ ...this.client.options(), query: { ...this.filters(), limit: 25, cursor } }));
      this.rows.update(current => append ? [...current, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      this.loaded.set(true);
    } catch (error) {
      this.feedback.set(explainPriceProblem(error));
    } finally { this.busy.set(false); }
  }
}
