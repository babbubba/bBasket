import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { IonButton } from '@ionic/angular';
import type {
  ReceiptLineResolution, ReceiptLineView, ReceiptProductSuggestion, ReceiptResolutionReview, ProductSuggestionInput,
} from '../api/generated/types.gen';
import { ProductDirectory } from '../shared/product-directory';

export interface AcceptEvent { lineIdentityId: string; productId: string; formatId: string | null; }
export interface ProposeEvent { lineIdentityId: string; suggestion: ProductSuggestionInput; }

interface Option { key: string; productId: string; formatId: string | null; ai: boolean; reason: string; }
interface Row {
  line: ReceiptLineView;
  entry: ReceiptLineResolution | null;
  attention: boolean;
  options: Option[];
  reasons: string[];
}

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
  NoChain: 'Insegna sconosciuta: il testo non può essere cercato nel catalogo.',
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
  UnknownChain: 'Insegna non riconosciuta.',
  AmbiguousChain: 'Più insegne corrispondono al nome dell’esercente.',
  NoMerchantName: 'Manca il nome dell’esercente.',
  NoStoreMatch: 'Nessun negozio corrisponde ai dati stampati.',
  StoreConflict: 'I dati stampati indicano negozi diversi.',
};
const provenanceLabels: Record<string, string> = {
  VerifiedAlias: 'Alias verificato', Manual: 'Scelto da te', AiProposal: 'Proposta AI, non verificata',
  Printed: 'Stampato', Unknown: 'Collegato',
};

@Component({
  selector: 'receipt-resolution',
  imports: [IonButton, NgTemplateOutlet],
  providers: [ProductDirectory],
  templateUrl: './receipt-resolution.html',
  styleUrl: './receipts.css',
})
export class ReceiptResolution {
  protected readonly directory = inject(ProductDirectory);
  readonly resolution = input.required<ReceiptResolutionReview | null | undefined>();
  readonly lines = input.required<ReceiptLineView[]>();
  readonly locked = input(false);
  readonly accept = output<AcceptEvent>();
  readonly clear = output<string>();
  readonly propose = output<ProposeEvent>();
  readonly useStore = output<string>();
  protected readonly ignored = signal<ReadonlySet<string>>(new Set());
  protected readonly proposing = signal<string | null>(null);
  protected readonly draftName = signal('');
  protected readonly draftBrand = signal('');
  protected readonly draftFormat = signal('');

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
  protected readonly storeCandidates = computed(() => {
    const store = this.resolution()?.store;
    return store?.kind === 'Candidates' ? store.candidates : [];
  });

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
  protected provenance(line: ReceiptLineView): string { return provenanceLabels[line.resolutionSource ?? 'Unknown'] ?? 'Collegato'; }
  protected ignore(key: string): void { this.ignored.update(current => new Set(current).add(key)); }

  protected openProposal(row: Row): void {
    this.proposing.set(row.line.lineIdentityId);
    this.draftName.set(row.entry?.proposal?.name ?? row.line.description ?? '');
    this.draftBrand.set(row.entry?.proposal?.brandHint ?? '');
    this.draftFormat.set(row.entry?.proposal?.formatHint ?? '');
  }

  protected sendProposal(): void {
    const id = this.proposing();
    const name = this.draftName().trim();
    if (!id || !name) return;
    this.propose.emit({ lineIdentityId: id, suggestion: { name, brandHint: this.draftBrand().trim() || null,
      formatHint: this.draftFormat().trim() || null, variant: null, merchandiseProductId: null, brandId: null } });
    this.proposing.set(null);
  }
}
