import { Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { listSpendingReceipts } from '../api/generated/sdk.gen';
import type { ListSpendingReceiptsData, SpendingReceiptView } from '../api/generated/types.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { describeChainStore } from '../shared/store-text';
import { StatusBadge } from '../shared/ui/status-badge';
import { latestRequest, withTicket } from '../shared/latest-request';
import { day } from '../shared/dates';
import { price } from './price-display';
import { receiptLink } from '../shared/receipt-link';

type Filters = NonNullable<ListSpendingReceiptsData['query']>;

/** Elenco degli scontrini di un gruppo di «La mia spesa», con il collegamento allo scontrino e, se possibile, all'associazione del punto vendita. */
@Component({
  selector: 'bb-spending-receipts',
  imports: [RouterLink, StatusBadge],
  template: `
    @if (busy() && !rows().length) { <p class="muted" role="status">Caricamento degli scontrini…</p> }
    @if (feedback()) {
      <p class="sr-feedback" role="alert">{{ feedback() }} <button class="btn btn-tertiary" type="button" (click)="retry()">Riprova</button></p>
    }
    @if (loaded() && !rows().length && !feedback()) { <p class="muted">Nessuno scontrino in questo gruppo.</p> }
    @if (rows().length) {
      <ul class="sr-list">
        @for (row of rows(); track row.receiptId) {
          @let linkable = row.identity !== 'Verified' && row.storeLink.possible;
          <li>
            <div class="sr-main">
              <strong class="tabular">{{ day(row.purchaseDate) }}</strong>
              <strong class="tabular">{{ price(row.declaredDue, row.currency) }}</strong>
            </div>
            <p class="sr-meta">
              @if (row.reconciliationStatus === 'Discrepancy') { <bb-status-badge tone="warning" label="Quadratura da verificare" /> }
              @if (row.identity === 'Verified') {
                {{ place(row) }}
              } @else if (row.printedMerchant) {
                <bb-status-badge label="Non verificato" /> Stampato: {{ row.printedMerchant }}@if (row.printedAddress) { · {{ row.printedAddress }} }
              } @else {
                <bb-status-badge label="Ignoto" /> Nessun punto vendita stampato
              }
            </p>
            <div class="sr-actions">
              <a class="text-link" routerLink="/" [queryParams]="receiptLink(row.receiptId, linkable)">
                {{ linkable ? 'Apri e associa il punto vendita' : 'Apri scontrino' }}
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
        <button class="btn btn-secondary" type="button" [disabled]="busy()" (click)="more()">
          {{ busy() ? 'Caricamento…' : 'Carica altri scontrini' }}
        </button>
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
  `,
})
export class SpendingReceipts {
  private readonly client = inject(ApiClient);
  private readonly requests = latestRequest();
  /** Gli stessi from/to/currency del riepilogo, più un solo selettore di gruppo. */
  readonly filters = input.required<Filters>();
  /**
   * Il server non accetta più la chiave del gruppo stampato (422 `invalid_printed_group`): «Riprova» rimanderebbe la stessa
   * chiave, quindi il genitore ricarica il riepilogo (con chiavi nuove) e chiude il gruppo.
   */
  readonly staleGroup = output<void>();
  protected readonly rows = signal<SpendingReceiptView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly feedback = signal('');
  protected readonly price = price;
  protected readonly day = day;
  protected readonly receiptLink = receiptLink;
  protected place(row: SpendingReceiptView): string {
    return describeChainStore(row.chainName, { address: row.storeAddress, city: row.storeCity });
  }

  constructor() {
    effect(() => {
      const filters = this.filters();
      untracked(() => this.reload(filters));
    });
  }

  protected retry(): void {
    this.reload(this.filters());
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    // Il pulsante è disattivato durante un caricamento: il cursore in mano sarebbe di una pagina che sta per essere sostituita.
    if (!cursor || this.busy()) return;
    await this.fetch(this.filters(), cursor);
  }

  /** Nuovo gruppo o nuovi filtri: annulla la richiesta in volo e riparte da capo. */
  private reload(filters: Filters): void {
    this.rows.set([]);
    this.next.set(null);
    this.loaded.set(false);
    void this.fetch(filters);
  }

  private async fetch(filters: Filters, cursor?: string): Promise<void> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listSpendingReceipts({
        ...withTicket(this.client.options(), ticket), query: { ...filters, limit: 25, cursor },
      }));
      if (!ticket.current()) return;
      this.rows.update(current => cursor ? [...current, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      this.loaded.set(true);
    } catch (error) {
      if (!ticket.current()) return;
      if (error instanceof RequestFailed && error.code === 'invalid_printed_group' && filters.printedGroup) this.staleGroup.emit();
      else this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
  }
}
