import { Component, inject, input, output, signal } from '@angular/core';
import { listMerchandiseProducts, searchCommercialProducts } from '../api/generated/sdk.gen';
import { ApiClient } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { latestRequest, withTicket } from '../shared/latest-request';
import { basisUnit } from './price-display';

export interface ProductChoice { kind: 'product' | 'family'; id: string; label: string }
type Candidate = { id: string; label: string; hints: string[] };

const catalogStatuses: Record<string, string> = {
  Verified: 'verificato', Proposed: 'proposta', Conflicting: 'in conflitto', Rejected: 'rifiutato', Deprecated: 'obsoleto',
};

/**
 * Ricerca per testo nel catalogo condiviso (solo prodotti verificati per i prodotti specifici). Non usa un form proprio, così
 * può stare dentro i filtri di una pagina; Invio avvia la ricerca. Emette la scelta, o `null` quando viene annullata.
 */
@Component({
  selector: 'bb-product-search',
  template: `
    <div class="product-search" role="search" [attr.aria-label]="label()">
      @if (allowFamily()) {
        <label class="field kind-field">Cerca per
          <select #type [value]="kind()" (change)="changeKind(type.value)">
            <option value="product">Prodotto specifico</option>
            <option value="family">Famiglia di prodotto</option>
          </select>
        </label>
      }
      <label class="field search-field">{{ label() }}
        <input #text type="search" maxlength="160" [placeholder]="placeholder()"
          (keydown.enter)="$event.preventDefault(); search(text.value)">
      </label>
      <button class="btn btn-secondary" type="button" (click)="search(text.value)">Cerca nel catalogo</button>
    </div>
    @if (feedback()) { <p class="product-search-note" role="alert">{{ feedback() }}</p> }
    @if (busy()) { <p class="product-search-note muted" role="status">Ricerca nel catalogo…</p> }
    @else if (searched() && !choices().length && !feedback()) {
      <p class="product-search-note muted" role="status">Nessun prodotto verificato trovato. Prova con un altro nome.</p>
    }
    @if (choices().length) {
      <label class="field results-field">Risultati
        <select #pick [value]="selected()" (change)="choose(pick.value)">
          <option value="">Scegli un risultato</option>
          @for (row of choices(); track row.id) { <option [value]="row.id" [selected]="row.id === selected()">{{ row.label }}</option> }
        </select>
      </label>
    }
  `,
  styles: `
    :host { display: contents; }
    .product-search { display: contents; }
    .product-search .field { margin: 0; font-weight: 600; min-width: 0; }
    .product-search .field input, .product-search .field select, .field select { font-weight: 400; min-width: 0; }
    .product-search-note { grid-column: 1 / -1; margin: 0; }
    /* L'etichetta del risultato porta la disambiguazione (base di confronto, stato, prefisso id):
       su una colonna sola verrebbe troncata proprio dove distingue due omonimi. */
    .results-field { grid-column: 1 / -1; }
    .field { margin: 0; font-weight: 600; min-width: 0; }
    .btn { justify-self: start; }
    /* «Famiglia di prodotto» non entra in una colonna sola della griglia dei filtri. */
    @media (min-width: 64rem) { .search-field, .kind-field { grid-column: span 2; } }
    @media (max-width: 47.99rem) { .btn { justify-self: stretch; } }
    @media (min-width: 23rem) and (max-width: 47.99rem) { .search-field, .btn { grid-column: 1 / -1; } }
  `,
})
export class ProductSearch {
  private readonly client = inject(ApiClient);
  private readonly requests = latestRequest();
  readonly allowFamily = input(false);
  readonly label = input('Cerca un prodotto verificato');
  readonly placeholder = input('Es. Coca-Cola Zero');
  readonly chosen = output<ProductChoice | null>();

  protected readonly kind = signal<'product' | 'family'>('product');
  protected readonly choices = signal<{ id: string; label: string }[]>([]);
  protected readonly selected = signal('');
  protected readonly searched = signal(false);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');

  protected changeKind(value: string): void {
    this.requests.cancel();
    this.busy.set(false);
    this.kind.set(value === 'family' ? 'family' : 'product');
    this.choices.set([]);
    this.searched.set(false);
    this.choose('');
  }

  protected choose(id: string): void {
    this.selected.set(id);
    const row = this.choices().find(item => item.id === id);
    this.chosen.emit(row ? { kind: this.kind(), id: row.id, label: row.label } : null);
  }

  /** Una nuova ricerca sostituisce quella in volo: conta solo il testo cercato per ultimo. */
  protected async search(value: string): Promise<void> {
    const q = value.trim();
    this.feedback.set('');
    if (!q) {
      this.requests.cancel();
      this.busy.set(false);
      this.feedback.set('Inserisci il nome da cercare.');
      return;
    }
    const ticket = this.requests.begin();
    this.choose('');
    this.choices.set([]);
    this.busy.set(true);
    this.searched.set(false);
    try {
      const kind = this.kind();
      const options = withTicket(this.client.options(), ticket);
      const { data } = kind === 'family'
        ? await this.client.read(listMerchandiseProducts({ ...options, query: { q, limit: 30 } }))
        : await this.client.read(searchCommercialProducts({ ...options, query: { q, limit: 30 } }));
      if (!ticket.current()) return;
      const candidates: Candidate[] = data.map(row => ({
        id: row.id,
        label: 'variant' in row && row.variant ? `${row.canonicalName} · ${row.variant}` : row.canonicalName,
        hints: 'preferredComparisonBasis' in row
          ? [`al ${basisUnit(row.preferredComparisonBasis)}`, catalogStatuses[row.status] ?? row.status]
          : [catalogStatuses[row.status] ?? row.status],
      }));
      const choices = this.disambiguate(candidates);
      this.choices.set(choices);
      this.searched.set(true);
      if (choices.length === 1 && choices[0]) this.choose(choices[0].id);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
  }

  /**
   * Due prodotti possono avere lo stesso nome canonico: il dettaglio è aggiunto solo alle etichette ambigue, con il primo
   * suggerimento che distingue davvero le voci in conflitto e, in mancanza, un prefisso dell'id.
   */
  private disambiguate(candidates: Candidate[]): { id: string; label: string }[] {
    const groups = new Map<string, Candidate[]>();
    for (const candidate of candidates) {
      const group = groups.get(candidate.label) ?? [];
      group.push(candidate);
      groups.set(candidate.label, group);
    }
    return candidates.map(candidate => {
      const group = groups.get(candidate.label) ?? [];
      if (group.length < 2) return { id: candidate.id, label: candidate.label };
      for (let index = 0; index < candidate.hints.length; index += 1) {
        const values = group.map(item => item.hints[index] ?? '');
        if (values.every(Boolean) && new Set(values).size === group.length) {
          return { id: candidate.id, label: `${candidate.label} · ${candidate.hints[index]}` };
        }
      }
      return { id: candidate.id, label: `${candidate.label} · #${candidate.id.slice(0, 8)}` };
    });
  }
}
