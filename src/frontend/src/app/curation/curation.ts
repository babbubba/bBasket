import { DatePipe } from '@angular/common';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import {
  approveProposalBundle, findStoreCandidates, getCommercialProduct, getRetailChain, getStore, getSubmittedProposalBundle, listBrands,
  listCatalogReviewItems, listRetailChains, listRetailerLegalEntities, listStores, listSubmittedProposalBundles,
  rejectProposalBundle, reportProposalBundleConflict, resolveCatalogReviewItem, searchCommercialProducts,
} from '../api/generated/sdk.gen';
import type {
  CatalogReviewItemView, ReviewBundleSummary, ReviewBundleView, ReviewItemView, ReviewMappingInput,
} from '../api/generated/types.gen';
import { ReceiptClient, RequestFailed } from '../receipts/receipt-client';
import { describeStore } from '../receipts/store-text';
import { RetailerDirectory } from '../shared/retailer-directory';
import { RetailerAdmin } from './retailer-admin';
import { explainProblem, itemTypes } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';
import { BasisLike, NutritionTable } from '../shared/nutrition';

type Tab = 'proposte' | 'sospesi' | 'insegne';
interface Reuse { id: string; name: string; version: number | string | null; }
interface Choice { id: string; name: string; detail?: string; }
type Ref = { id?: string | null; key?: string | null } | null;
type Payload = { chain?: Ref; legalEntity?: Ref; name?: string; legalName?: string; vatNumber?: string | null; country?: string | null;
  storeCode?: string | null; address?: string | null; city?: string | null; postalCode?: string | null };
const retailerTypes = new Set(['RetailChain', 'RetailerLegalEntity', 'Store']);
const conflictCodes = new Set(['retailer_match_ambiguous', 'store_address_conflict']);
const matchText: Record<string, string> = { Code: 'codice negozio', Address: 'indirizzo' };

const recordReasons: Record<string, string> = {
  SourceRevoked: 'L’unica fonte autorizzata ha revocato la condivisione.',
};
const fieldLabels: Record<string, string> = {
  name: 'Nome', country: 'Paese', variant: 'Variante', netQuantity: 'Netto', netUnit: 'Unità netta', packCount: 'Pezzi',
  saleUnit: 'Unità di vendita', validFrom: 'Valido dal', validTo: 'Valido fino al', gtin: 'GTIN', rawExample: 'Testo stampato',
  printedCode: 'Codice stampato', aliases: 'Alias', synonyms: 'Sinonimi', legalName: 'Ragione sociale', vatNumber: 'Partita IVA',
  storeCode: 'Codice negozio', address: 'Indirizzo', city: 'Città', postalCode: 'CAP',
};
const retailerFields = new Set(['name', 'country', 'aliases', 'legalName', 'vatNumber', 'storeCode', 'address', 'city', 'postalCode']);

@Component({
  selector: 'basket-curation',
  imports: [DatePipe, PageHeader, StatusBadge, NutritionTable, RetailerAdmin],
  providers: [ReceiptClient, ProductDirectory, RetailerDirectory],
  templateUrl: './curation.html',
  styleUrls: ['../catalog/catalog-ui.css'],
})
export class Curation {
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(ProductDirectory);
  protected readonly retailers = inject(RetailerDirectory);
  protected readonly types = itemTypes;
  protected readonly tab = signal<Tab>('proposte');
  protected readonly queue = signal<ReviewBundleSummary[]>([]);
  protected readonly bundle = signal<ReviewBundleView | null>(null);
  protected readonly reuse = signal<ReadonlyMap<string, Reuse>>(new Map());
  protected readonly searching = signal<string | null>(null);
  protected readonly choices = signal<Choice[]>([]);
  protected readonly suggestions = signal<ReadonlyMap<string, Choice[]>>(new Map());
  protected readonly conflict = signal<string | null>(null);
  protected readonly reasonText = signal('');
  protected readonly deciding = signal<'reject' | 'conflict' | null>(null);
  protected readonly records = signal<CatalogReviewItemView[]>([]);
  protected readonly showResolved = signal(false);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.loadQueue());
    });
  }

  protected show(tab: Tab): void {
    this.tab.set(tab);
    this.feedback.set('');
    this.notice.set('');
    if (tab === 'proposte') void this.loadQueue();
    else if (tab === 'sospesi') void this.loadRecords();
  }

  protected async loadQueue(): Promise<void> {
    await this.run(async () => {
      this.queue.set((await this.client.read(listSubmittedProposalBundles({ ...this.client.options(), query: { limit: 50 } }))).data);
    });
    // Collegamento diretto da «Le mie proposte»: ?bundle=<id> apre la proposta in attesa indicata.
    const wanted = this.route.snapshot.queryParamMap.get('bundle');
    if (wanted && !this.bundle() && this.queue().some(row => row.id === wanted)) await this.openBundle(wanted);
  }

  protected loadRecords(): Promise<void> {
    return this.run(async () => {
      const { data } = await this.client.read(listCatalogReviewItems({ ...this.client.options(),
        query: { includeResolved: this.showResolved(), limit: 50 } }));
      this.records.set(data);
      await this.directory.ensure(data.filter(row => row.entityType === 'CommercialProduct').map(row => row.entityId));
    });
  }

  protected toggleResolved(): void {
    this.showResolved.update(value => !value);
    void this.loadRecords();
  }

  protected openBundle(id: string): Promise<void> {
    this.reuse.set(new Map());
    this.suggestions.set(new Map());
    this.conflict.set(null);
    this.searching.set(null);
    this.deciding.set(null);
    this.reasonText.set('');
    return this.run(async () => {
      const { data } = await this.client.read(getSubmittedProposalBundle({ ...this.client.options(), path: { id } }));
      this.bundle.set(data);
      await this.directory.ensure(data.items.map(item => this.nutrition(item)?.productId));
      await this.retailers.ensureChains(data.items.map(item => this.payload(item).chain?.id));
    });
  }

  protected closeBundle(): void {
    this.bundle.set(null);
  }

  protected fields(item: ReviewItemView): { label: string; value: string }[] {
    const raw = (item.fields ?? {}) as Record<string, unknown>;
    return Object.entries(raw)
      .filter(([key, value]) => key in fieldLabels && !(retailerTypes.has(item.type) && !retailerFields.has(key)) && value !== null && value !== undefined && value !== ''
        && !(Array.isArray(value) && !value.length))
      .map(([key, value]) => ({ label: fieldLabels[key] ?? key, value: Array.isArray(value) ? value.join(', ') : String(value) }));
  }

  // Nutrition bundle items carry only the validated table (fields.profile) and global product ids: no images or workspace data.
  protected nutrition(item: ReviewItemView): { productId: string | null; formatId: string | null; validFrom: string | null; bases: BasisLike[] } | null {
    if (item.type !== 'NutritionProfile') return null;
    const raw = (item.fields ?? {}) as { product?: { id?: string | null }; format?: { id?: string | null } | null;
      profile?: { validFrom?: string | null; bases?: BasisLike[] } };
    return { productId: raw.product?.id ?? null, formatId: raw.format?.id ?? null, validFrom: raw.profile?.validFrom ?? null,
      bases: raw.profile?.bases ?? [] };
  }

  protected reusable(item: ReviewItemView): boolean {
    return item.type === 'Brand' || item.type === 'CommercialProduct' || retailerTypes.has(item.type);
  }

  protected isRetailer(item: ReviewItemView): boolean { return retailerTypes.has(item.type); }

  protected payload(item: ReviewItemView): Payload { return (item.fields ?? {}) as Payload; }

  /** Titolo italiano di una voce di insegna, società o punto vendita (la descrizione del server è in inglese). */
  protected retailerTitle(item: ReviewItemView): string {
    const p = this.payload(item);
    switch (item.type) {
      case 'RetailChain': return `${p.name ?? ''}${p.country ? ` (${p.country})` : ''}`;
      case 'RetailerLegalEntity': return `${p.legalName ?? ''}${p.vatNumber ? ` · P. IVA ${p.vatNumber}` : ''}`;
      default: return describeStore(p);
    }
  }

  /** Insegna o società a cui un punto vendita si riferisce: voce della stessa proposta o record del catalogo. */
  protected refLabel(bundle: ReviewBundleView, ref: Ref | undefined, kind: 'chain' | 'legal'): string {
    if (!ref) return '';
    if (ref.key) {
      const other = bundle.items.find(row => row.key === ref.key);
      return other ? `${this.retailerTitle(other)} (nuova, nella stessa proposta)` : '';
    }
    if (!ref.id) return '';
    return kind === 'chain' ? this.retailers.chainName(ref.id) : 'Società già nel catalogo';
  }

  // Optional reuse of an existing canonical record, found with a catalog search.
  protected async search(item: ReviewItemView, event: Event): Promise<void> {
    event.preventDefault();
    const q = String(new FormData(event.target as HTMLFormElement).get('q') ?? '').trim();
    if (!q) return;
    await this.run(async () => {
      if (retailerTypes.has(item.type)) {
        this.choices.set(await this.retailerChoices(item, q));
      } else if (item.type === 'Brand') {
        const { data } = await this.client.read(listBrands({ ...this.client.options(), query: { q, limit: 10 } }));
        this.choices.set(data.map(row => ({ id: row.id, name: row.name })));
      } else {
        const { data } = await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 10 } }));
        this.choices.set(data.map(row => ({ id: row.id, name: `${row.canonicalName}${row.variant ? ` · ${row.variant}` : ''}` })));
      }
    });
  }

  /** Record esistenti che possono corrispondere a una voce di insegna, società o punto vendita. */
  private async retailerChoices(item: ReviewItemView, q: string): Promise<Choice[]> {
    if (item.type === 'RetailChain') {
      const { data } = await this.client.read(listRetailChains({ ...this.client.options(), query: { q, limit: 10 } }));
      return data.map(row => ({ id: row.id, name: `${row.canonicalName} (${row.country})`,
        detail: row.aliases.length ? `Alias: ${row.aliases.join(', ')}` : undefined }));
    }
    if (item.type === 'RetailerLegalEntity') {
      const { data } = await this.client.read(listRetailerLegalEntities({ ...this.client.options(), query: { q, limit: 10 } }));
      return data.map(row => ({ id: row.id, name: `${row.legalName} (${row.country})`, detail: row.vatNumber ? `P. IVA ${row.vatNumber}` : undefined }));
    }
    const chainId = this.chainOf(this.payload(item));
    if (!chainId) return [];
    const { data } = await this.client.read(listStores({ ...this.client.options(), query: { chainId, limit: 100 } }));
    const words = q.toLowerCase().split(/\s+/).filter(Boolean);
    return data.filter(row => words.every(word => [row.address, row.city, row.postalCode, row.storeCode].filter(Boolean).join(' ').toLowerCase().includes(word)))
      .slice(0, 20).map(row => ({ id: row.id, name: describeStore(row) }));
  }

  /** Insegna esistente di un punto vendita: l'id indicato dal proponente o l'insegna scelta per riuso nella stessa proposta. */
  private chainOf(p: Payload): string | null {
    if (p.chain?.id) return p.chain.id;
    return p.chain?.key ? this.reuse().get(p.chain.key)?.id ?? null : null;
  }

  /** Dopo un 409: propone i record esistenti con cui la voce collide (stessa insegna, stessa società, stesso codice o indirizzo). */
  private async suggest(bundle: ReviewBundleView): Promise<void> {
    const found = new Map<string, Choice[]>();
    for (const item of bundle.items.filter(row => retailerTypes.has(row.type) && !this.reuse().has(row.key))) {
      const p = this.payload(item);
      try {
        if (item.type === 'RetailChain') {
          found.set(item.key, await this.retailerChoices(item, p.name ?? ''));
        } else if (item.type === 'RetailerLegalEntity') {
          const { data } = await this.client.read(listRetailerLegalEntities({ ...this.client.options(),
            query: p.vatNumber ? { vatNumber: p.vatNumber, limit: 10 } : { q: p.legalName ?? '', limit: 10 } }));
          found.set(item.key, data.map(row => ({ id: row.id, name: `${row.legalName} (${row.country})`, detail: row.vatNumber ? `P. IVA ${row.vatNumber}` : undefined })));
        } else {
          const chainId = this.chainOf(p);
          if (!chainId) continue;
          const { data } = await this.client.read(findStoreCandidates({ ...this.client.options(), body: {
            chainId, storeCode: p.storeCode ?? null, address: p.address ?? null, postalCode: p.postalCode ?? null,
            country: p.country ?? null, vatNumber: null } }));
          found.set(item.key, data.candidates.map(row => {
            const why = row.matches.map(match => matchText[match]).filter(Boolean).join(' e ');
            return { id: row.store.id, name: describeStore(row.store), detail: why ? `Coincide per ${why}` : undefined };
          }));
        }
      } catch { /* i suggerimenti sono facoltativi: la ricerca manuale resta disponibile */ }
    }
    this.suggestions.set(found);
  }

  protected async useExisting(item: ReviewItemView, choice: Choice): Promise<void> {
    await this.run(async () => {
      let version: number | string | null = null;
      if (item.type === 'CommercialProduct') {
        version = (await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      } else if (item.type === 'RetailChain') {
        version = (await this.client.read(getRetailChain({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      } else if (item.type === 'Store') {
        version = (await this.client.read(getStore({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
      }
      this.reuse.update(current => new Map(current).set(item.key, { id: choice.id, name: choice.name, version }));
      this.searching.set(null);
      this.choices.set([]);
    });
  }

  protected dropReuse(key: string): void {
    this.reuse.update(current => {
      const next = new Map(current);
      next.delete(key);
      return next;
    });
  }

  protected approve(): Promise<void> {
    const bundle = this.bundle();
    if (!bundle) return Promise.resolve();
    const mappings: ReviewMappingInput[] = [...this.reuse()].map(([key, value]) =>
      ({ key, reuseCanonicalId: value.id, expectedGlobalVersion: value.version }));
    return this.run(async () => {
      try {
        await this.client.mutate(['approve', bundle.id, bundle.version, mappings], undefined,
          headers => approveProposalBundle({ ...this.client.options(), headers, path: { id: bundle.id },
            body: { expectedVersion: bundle.version, mappings: mappings.length ? mappings : null } }));
      } catch (error) {
        // Il record esiste già (o è ambiguo): il curatore sceglie quale riusare, senza che il server indovini.
        if (error instanceof RequestFailed && conflictCodes.has(error.code)) {
          this.conflict.set(error.code);
          await this.suggest(bundle);
        }
        throw error;
      }
      await this.finish('Proposta approvata: i record sono ora nel catalogo condiviso.');
    });
  }

  protected decide(kind: 'reject' | 'conflict'): Promise<void> {
    const bundle = this.bundle();
    const reason = this.reasonText().trim();
    if (!bundle || !reason) return Promise.resolve();
    return this.run(async () => {
      await this.client.mutate([kind, bundle.id, bundle.version, reason], undefined, headers => {
        const request = { ...this.client.options(), headers, path: { id: bundle.id }, body: { expectedVersion: bundle.version, reason } };
        return kind === 'reject' ? rejectProposalBundle(request) : reportProposalBundleConflict(request);
      });
      await this.finish(kind === 'reject' ? 'Proposta rifiutata.' : 'Proposta segnalata come in conflitto.');
    });
  }

  private async finish(message: string): Promise<void> {
    this.bundle.set(null);
    this.deciding.set(null);
    this.reasonText.set('');
    await this.loadQueue();
    this.notice.set(message);
  }

  protected recordTitle(row: CatalogReviewItemView): string {
    return row.entityType === 'CommercialProduct' ? this.directory.name(row.entityId)
      : `${this.types[row.entityType] ?? row.entityType} ${row.entityId.slice(0, 8)}`;
  }

  protected recordReason(code: string): string {
    return recordReasons[code] ?? 'Il record richiede una verifica.';
  }

  protected resolve(row: CatalogReviewItemView, resolution: 'Reinstate' | 'Deprecate'): Promise<void> {
    return this.run(async () => {
      await this.client.mutate(['resolve', row.id, resolution], undefined,
        headers => resolveCatalogReviewItem({ ...this.client.options(), headers, path: { id: row.id }, body: { resolution } }));
      const { data } = await this.client.read(listCatalogReviewItems({ ...this.client.options(),
        query: { includeResolved: this.showResolved(), limit: 50 } }));
      this.records.set(data);
      this.notice.set(resolution === 'Reinstate' ? 'Record ripristinato come verificato.' : 'Record reso obsoleto.');
    });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    try { await work(); }
    catch (error) { this.feedback.set(explainProblem(error)); }
    finally { this.busy.set(false); }
  }
}
