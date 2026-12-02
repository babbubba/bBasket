import { DatePipe } from '@angular/common';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import {
  approveProposalBundle, getCommercialProduct, getSubmittedProposalBundle, listBrands, listCatalogReviewItems,
  listSubmittedProposalBundles, rejectProposalBundle, reportProposalBundleConflict, resolveCatalogReviewItem,
  searchCommercialProducts,
} from '../api/generated/sdk.gen';
import type {
  CatalogReviewItemView, ReviewBundleSummary, ReviewBundleView, ReviewItemView, ReviewMappingInput,
} from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem, itemTypes } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';
import { BasisLike, NutritionTable } from '../shared/nutrition';

type Tab = 'proposte' | 'sospesi';
interface Reuse { id: string; name: string; version: number | string | null; }
interface Choice { id: string; name: string; }

const recordReasons: Record<string, string> = {
  SourceRevoked: 'L’unica fonte autorizzata ha revocato la condivisione.',
};
const fieldLabels: Record<string, string> = {
  name: 'Nome', country: 'Paese', variant: 'Variante', netQuantity: 'Netto', netUnit: 'Unità netta', packCount: 'Pezzi',
  saleUnit: 'Unità di vendita', validFrom: 'Valido dal', validTo: 'Valido fino al', gtin: 'GTIN', rawExample: 'Testo stampato',
  printedCode: 'Codice stampato', aliases: 'Alias', synonyms: 'Sinonimi',
};

@Component({
  selector: 'basket-curation',
  imports: [DatePipe, PageHeader, StatusBadge, NutritionTable],
  providers: [ReceiptClient, ProductDirectory],
  templateUrl: './curation.html',
  styleUrls: ['../catalog/catalog-ui.css'],
})
export class Curation {
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(ProductDirectory);
  protected readonly types = itemTypes;
  protected readonly tab = signal<Tab>('proposte');
  protected readonly queue = signal<ReviewBundleSummary[]>([]);
  protected readonly bundle = signal<ReviewBundleView | null>(null);
  protected readonly reuse = signal<ReadonlyMap<string, Reuse>>(new Map());
  protected readonly searching = signal<string | null>(null);
  protected readonly choices = signal<Choice[]>([]);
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
    void (tab === 'proposte' ? this.loadQueue() : this.loadRecords());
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
    this.searching.set(null);
    this.deciding.set(null);
    this.reasonText.set('');
    return this.run(async () => {
      const { data } = await this.client.read(getSubmittedProposalBundle({ ...this.client.options(), path: { id } }));
      this.bundle.set(data);
      await this.directory.ensure(data.items.map(item => this.nutrition(item)?.productId));
    });
  }

  protected closeBundle(): void {
    this.bundle.set(null);
  }

  protected fields(item: ReviewItemView): { label: string; value: string }[] {
    const raw = (item.fields ?? {}) as Record<string, unknown>;
    return Object.entries(raw)
      .filter(([key, value]) => key in fieldLabels && value !== null && value !== undefined && value !== ''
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
    return item.type === 'Brand' || item.type === 'CommercialProduct';
  }

  // Optional reuse of an existing canonical record, found with a catalog search.
  protected async search(item: ReviewItemView, event: Event): Promise<void> {
    event.preventDefault();
    const q = String(new FormData(event.target as HTMLFormElement).get('q') ?? '').trim();
    if (!q) return;
    await this.run(async () => {
      if (item.type === 'Brand') {
        const { data } = await this.client.read(listBrands({ ...this.client.options(), query: { q, limit: 10 } }));
        this.choices.set(data.map(row => ({ id: row.id, name: row.name })));
      } else {
        const { data } = await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 10 } }));
        this.choices.set(data.map(row => ({ id: row.id, name: `${row.canonicalName}${row.variant ? ` · ${row.variant}` : ''}` })));
      }
    });
  }

  protected async useExisting(item: ReviewItemView, choice: Choice): Promise<void> {
    await this.run(async () => {
      let version: number | string | null = null;
      if (item.type === 'CommercialProduct') {
        version = (await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: choice.id } }))).data.version ?? null;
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
      await this.client.mutate(['approve', bundle.id, bundle.version, mappings], undefined,
        headers => approveProposalBundle({ ...this.client.options(), headers, path: { id: bundle.id },
          body: { expectedVersion: bundle.version, mappings: mappings.length ? mappings : null } }));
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
