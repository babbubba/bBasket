import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { listBrands, listMerchandiseProducts, searchCommercialProducts } from '../api/generated/sdk.gen';
import type {
  CommercialProductView, MerchandiseProductView, ReceiptLineResolution, ReceiptLineView, ReceiptProductSuggestion,
  ReceiptResolutionReview, ProductSuggestionInput,
} from '../api/generated/types.gen';
import { ProductDirectory } from '../shared/product-directory';
import { explain, ReceiptClient } from './receipt-client';
import { lineExtras, proposalExtras, proposalStatusLabels } from './receipt-extras';

export interface AcceptEvent { lineIdentityId: string; productId: string; formatId: string | null; }
export interface ProposeEvent { lineIdentityId: string; suggestion: ProductSuggestionInput; }
export type ProposeOutcome = { ok: true } | { ok: false; message: string };

interface Option { key: string; productId: string; formatId: string | null; ai: boolean; reason: string; }
interface Row {
  line: ReceiptLineView;
  entry: ReceiptLineResolution | null;
  attention: boolean;
  options: Option[];
  reasons: string[];
}
type Tone = 'ok' | 'attention';

const reasonLabels: Record<string, string> = {
  FormatEvidenceConflict: 'Il peso stampato non coincide con il formato del catalogo.',
  FormatNotValid: 'Il formato del catalogo non era valido alla data dell’acquisto.',
  FormatUnresolved: 'Formato non determinato: controlla la confezione.',
  FormatChanged: 'La confezione è cambiata: verifica il formato.',
  IdentifierConflict: 'Il codice a barre indica prodotti diversi.',
  ScopeConflict: 'Gli alias del catalogo sono in conflitto per questa insegna.',
  AliasCollision: 'Il testo corrisponde a più prodotti.',
  PrivateOverrideConflict: 'La tua scelta personale è in conflitto con il catalogo.',
  GenericText: 'Il testo è troppo generico per riconoscere il prodotto.',
  InvalidGtin: 'Il codice a barre non è valido.',
  NoChain: 'Insegna sconosciuta: il testo non può essere cercato tra gli alias, ma puoi cercare il prodotto nel catalogo o proporlo.',
  NoText: 'La riga non ha testo da riconoscere.',
  ProductNotVerified: 'Il prodotto del catalogo non è più verificato.',
  PendingProposal: 'Esiste una proposta in attesa di approvazione.',
  ProductMerged: 'Il prodotto è stato unito a un altro: verifica il formato.',
  MissingPurchaseDate: 'Manca la data dell’acquisto: il formato non è stato scelto.',
  ResolverFailed: 'Il riconoscimento automatico non è riuscito per questa riga.',
  ClassifierFailed: 'La classificazione automatica non è riuscita.',
  ResolutionBudgetExhausted: 'Limite di analisi raggiunto: riga non analizzata.',
  ResolutionTimeout: 'Tempo di analisi scaduto: riga non analizzata.',
  ResolutionUnavailable: 'Riconoscimento automatico non disponibile.',
  UnknownChain: 'L’insegna stampata non è ancora nel catalogo.',
  AmbiguousChain: 'Più insegne corrispondono al nome dell’esercente.',
  NoMerchantName: 'Manca il nome dell’esercente.',
  NoStoreMatch: 'Nessun punto vendita corrisponde ai dati stampati.',
  StoreConflict: 'Codice e indirizzo stampati indicano punti vendita diversi.',
  StoreAddressAmbiguous: 'Lo stesso indirizzo corrisponde a più punti vendita.',
  StoreCodeUnknown: 'Il codice negozio stampato non è nel catalogo per questa insegna.',
  StoreCandidatesOnly: 'Nessuna corrispondenza esatta: i punti vendita indicati sono solo simili, sceglilo tu.',
};
const provenanceLabels: Record<string, string> = {
  VerifiedAlias: 'Alias verificato', Manual: 'Scelto da te', AiProposal: 'Proposta AI, non verificata',
  Printed: 'Da testo stampato', Unknown: '',
};

@Component({
  selector: 'receipt-resolution',
  imports: [IonButton, NgTemplateOutlet, RouterLink],
  providers: [ProductDirectory],
  templateUrl: './receipt-resolution.html',
  styleUrl: './receipts.css',
})
export class ReceiptResolution {
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(ProductDirectory);
  readonly resolution = input.required<ReceiptResolutionReview | null | undefined>();
  readonly lines = input.required<ReceiptLineView[]>();
  readonly locked = input(false);
  readonly curator = input(false);
  /** Crea la proposta dalla riga: il modulo resta aperto e conserva i dati finché l'esito non è positivo. */
  readonly create = input.required<(event: ProposeEvent) => Promise<ProposeOutcome>>();
  readonly accept = output<AcceptEvent>();
  readonly clear = output<string>();
  readonly recompute = output<void>();
  readonly sendBundle = output<string>();
  protected readonly ignored = signal<ReadonlySet<string>>(new Set());

  // Modulo «Proponi manualmente al catalogo».
  protected readonly proposing = signal<string | null>(null);
  protected readonly draftName = signal('');
  protected readonly draftBrand = signal('');
  protected readonly draftVariant = signal('');
  protected readonly draftFormat = signal('');
  protected readonly draftFamily = signal('');
  protected readonly formError = signal('');
  protected readonly formBusy = signal(false);
  protected readonly families = signal<MerchandiseProductView[]>([]);

  // Ricerca nel catalogo globale («Cerca prodotto nel catalogo»).
  protected readonly searching = signal<string | null>(null);
  protected readonly searchText = signal('');
  protected readonly searchResults = signal<CommercialProductView[] | null>(null);
  protected readonly searchBusy = signal(false);
  protected readonly searchError = signal('');
  protected readonly formatChoice = signal<Readonly<Record<string, string>>>({});

  // Creazione multipla.
  protected readonly selected = signal<ReadonlySet<string>>(new Set());
  protected readonly batchBusy = signal(false);
  protected readonly batchResults = signal<Readonly<Record<string, string>>>({});

  private readonly brandCache = new Map<string, string | null>();
  private familiesLoaded = false;

  protected readonly rows = computed<Row[]>(() => {
    const entries = new Map((this.resolution()?.lines ?? []).map(entry => [entry.lineIdentityId, entry]));
    return this.lines().flatMap(line => {
      const entry = entries.get(line.lineIdentityId) ?? null;
      const relevant = line.productId != null || line.kind === 'Product' || line.kind === 'Unknown';
      if (!relevant) return [];
      const options = entry && !entry.stale ? this.optionsOf(entry, line) : [];
      const reasons = entry && !entry.stale ? entry.reasons : [];
      const attention = !line.productId || !!entry?.needsReview || !!entry?.stale;
      return [{ line, entry, attention, options, reasons }];
    }).sort((a, b) => Number(b.attention) - Number(a.attention));
  });
  protected readonly attention = computed(() => this.rows().filter(row => row.attention));
  protected readonly settled = computed(() => this.rows().filter(row => !row.attention));
  // Righe senza prodotto né proposta con un nome suggerito: candidate alla creazione multipla.
  protected readonly batchRows = computed(() => this.rows().filter(row => !row.line.productId && !lineExtras(row.line).proposalId
    && !!this.suggestedName(row)));

  constructor() {
    effect(() => {
      const ids = [...this.lines().map(line => line.productId),
        ...(this.resolution()?.lines ?? []).flatMap(entry => [entry.suggestion?.productId, ...entry.candidates.map(item => item.productId)])];
      untracked(() => void this.directory.ensure(ids));
    });
  }

  private optionsOf(entry: ReceiptLineResolution, line: ReceiptLineView): Option[] {
    const all: ReceiptProductSuggestion[] = [...(entry.suggestion ? [entry.suggestion] : []), ...entry.candidates];
    const seen = new Set<string>();
    return all.flatMap(item => {
      const key = `${item.productId}:${item.formatId ?? ''}`;
      const id = `${line.lineIdentityId}:${key}`;
      if (seen.has(key) || this.ignored().has(id) || (line.productId === item.productId && (line.formatId ?? null) === (item.formatId ?? null))) return [];
      seen.add(key);
      return [{ key: id, productId: item.productId, formatId: item.formatId, ai: item.provenance === 'AiProposal',
        reason: item.reason ?? '' }];
    });
  }

  protected reason(code: string): string { return reasonLabels[code] ?? 'Richiede una verifica.'; }
  protected provenance(line: ReceiptLineView): string { return provenanceLabels[line.resolutionSource ?? 'Unknown'] ?? ''; }
  protected ignore(key: string): void { this.ignored.update(current => new Set(current).add(key)); }

  protected title(row: Row): string {
    return lineExtras(row.line).displayName || row.line.description || row.line.rawText || 'Voce';
  }

  /** Nome commerciale suggerito: la proposta AI della riga, altrimenti il nome mostrato se arriva dall'AI. */
  protected suggestedName(row: Row): string {
    const extras = lineExtras(row.line);
    return row.entry?.proposal?.name || (extras.nameSource === 'Ai' ? extras.displayName ?? '' : '');
  }

  /** Stato distinto della riga: mai «Non riconosciuto» se esiste una proposta collegata. */
  protected state(row: Row): { label: string; tone: Tone } {
    const extras = lineExtras(row.line);
    if (row.line.productId) {
      return { label: row.line.resolutionSource === 'AiProposal' ? 'Proposta AI, non verificata' : 'Prodotto collegato al catalogo',
        tone: row.line.resolutionSource === 'AiProposal' ? 'attention' : 'ok' };
    }
    if (extras.proposalId) {
      const status = extras.proposalStatus ?? '';
      return { label: proposalStatusLabels[status] ?? 'Proposta collegata', tone: status === 'Approved' ? 'ok' : 'attention' };
    }
    if (row.entry?.proposal) return { label: 'Proposta AI non salvata', tone: 'attention' };
    return { label: 'Non riconosciuto', tone: 'attention' };
  }

  protected proposalLink(row: Row): string | null { return lineExtras(row.line).proposalBundleId ?? null; }
  protected canSend(row: Row): boolean {
    const extras = lineExtras(row.line);
    return !!extras.proposalBundleId && extras.proposalStatus === 'Draft';
  }

  // Modulo di proposta ---------------------------------------------------------------------------------------------

  protected openProposal(row: Row): void {
    const proposal = row.entry?.proposal;
    const merchandise = row.entry?.merchandise;
    this.searching.set(null);
    this.proposing.set(row.line.lineIdentityId);
    this.formError.set('');
    this.draftName.set(this.prefill(row).name ?? '');
    this.draftBrand.set(proposal?.brandHint ?? '');
    this.draftVariant.set(proposalExtras(proposal).variant ?? '');
    this.draftFormat.set(proposal?.formatHint ?? '');
    this.draftFamily.set(merchandise?.decision === 'Existing' ? merchandise.merchandiseProductId ?? '' : '');
    void this.loadFamilies();
  }

  /** Valori iniziali (tutti modificabili) presi dalla proposta AI e dal classificatore; senza proposta, dal nome mostrato. */
  private prefill(row: Row): ProductSuggestionInput {
    const proposal = row.entry?.proposal;
    const merchandise = row.entry?.merchandise;
    return {
      name: proposal?.name || lineExtras(row.line).displayName || row.line.description || null,
      brandHint: proposal?.brandHint ?? null,
      formatHint: proposal?.formatHint ?? null,
      variant: proposalExtras(proposal).variant ?? null,
      merchandiseProductId: merchandise?.decision === 'Existing' ? merchandise.merchandiseProductId : null,
      brandId: null,
    };
  }

  private async loadFamilies(): Promise<void> {
    if (this.familiesLoaded) return;
    this.familiesLoaded = true;
    try {
      this.families.set((await this.client.read(listMerchandiseProducts({ ...this.client.options(), query: { limit: 100 } }))).data);
    } catch {
      this.familiesLoaded = false;
    }
  }

  /** Marca esistente con lo stesso nome (se c'è): il suggerimento porta il nome, l'id si ricava dal catalogo. */
  private async brandIdFor(name: string | null): Promise<string | null> {
    const wanted = name?.trim().toLowerCase();
    if (!wanted) return null;
    if (this.brandCache.has(wanted)) return this.brandCache.get(wanted) ?? null;
    try {
      const { data } = await this.client.read(listBrands({ ...this.client.options(), query: { q: name!.trim(), limit: 20 } }));
      const found = data.find(brand => brand.name.trim().toLowerCase() === wanted
        || brand.aliases.some(alias => alias.trim().toLowerCase() === wanted))?.id ?? null;
      this.brandCache.set(wanted, found);
      return found;
    } catch {
      return null;
    }
  }

  protected async sendProposal(): Promise<void> {
    const id = this.proposing();
    const name = this.draftName().trim();
    if (!id || !name || this.formBusy()) return;
    this.formBusy.set(true);
    this.formError.set('');
    try {
      const brand = this.draftBrand().trim() || null;
      const outcome = await this.create()({ lineIdentityId: id, suggestion: { name, brandHint: brand,
        formatHint: this.draftFormat().trim() || null, variant: this.draftVariant().trim() || null,
        merchandiseProductId: this.draftFamily() || null, brandId: await this.brandIdFor(brand) } });
      if (outcome.ok) this.proposing.set(null);
      else this.formError.set(outcome.message);
    } finally {
      this.formBusy.set(false);
    }
  }

  // Creazione multipla ---------------------------------------------------------------------------------------------

  protected toggleSelected(id: string, on: boolean): void {
    this.selected.update(current => { const next = new Set(current); if (on) next.add(id); else next.delete(id); return next; });
  }

  protected selectAll(on: boolean): void {
    this.selected.set(on ? new Set(this.batchRows().map(row => row.line.lineIdentityId)) : new Set());
  }

  protected async createSelected(): Promise<void> {
    if (this.batchBusy()) return;
    this.batchBusy.set(true);
    this.batchResults.set({});
    try {
      for (const row of this.batchRows().filter(item => this.selected().has(item.line.lineIdentityId))) {
        const suggestion = this.prefill(row);
        if (!suggestion.name) continue;
        const outcome = await this.create()({ lineIdentityId: row.line.lineIdentityId,
          suggestion: { ...suggestion, brandId: await this.brandIdFor(suggestion.brandHint) } });
        this.batchResults.update(current => ({ ...current, [row.line.lineIdentityId]: outcome.ok ? 'Proposta creata.' : outcome.message }));
        if (outcome.ok) this.toggleSelected(row.line.lineIdentityId, false);
      }
    } finally {
      this.batchBusy.set(false);
    }
  }

  // Ricerca nel catalogo -------------------------------------------------------------------------------------------

  protected openSearch(row: Row): void {
    this.proposing.set(null);
    this.searching.set(row.line.lineIdentityId);
    this.searchResults.set(null);
    this.searchError.set('');
    this.searchText.set(this.suggestedName(row) || lineExtras(row.line).displayName || row.line.description || '');
  }

  protected async search(): Promise<void> {
    const q = this.searchText().trim();
    if (q.length < 2 || this.searchBusy()) return;
    this.searchBusy.set(true);
    this.searchError.set('');
    try {
      const { data } = await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 10 } }));
      this.searchResults.set(data);
      await this.directory.ensure(data.map(product => product.id));
    } catch (error) {
      this.searchError.set(explain(error));
    } finally {
      this.searchBusy.set(false);
    }
  }

  protected formatsOf(productId: string) { return this.directory.detail(productId)?.formats ?? []; }
  protected chooseFormat(productId: string, formatId: string): void {
    this.formatChoice.update(current => ({ ...current, [productId]: formatId }));
  }

  protected link(row: Row, product: CommercialProductView): void {
    this.accept.emit({ lineIdentityId: row.line.lineIdentityId, productId: product.id, formatId: this.formatChoice()[product.id] || null });
    this.searching.set(null);
  }
}
