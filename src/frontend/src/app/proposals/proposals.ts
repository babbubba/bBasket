import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import {
  createProposalBundle, listBrands, listContributionAuthorizations, listProposalBundles, listRetailChains,
  previewProposalRelink, proposeAndApproveContextually, relinkPublishedRevisions, submitProposalBundle,
  withdrawProposalBundle,
} from '../api/generated/sdk.gen';
import type {
  BrandView, ContributionView, ProposalBundleView, ProposalItemInput, ProposalItemView, RelinkPreviewView,
  RelinkResultView, RetailChainView,
} from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { bundleStatus, explainProblem, itemTypes } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';

type Payload = { name?: string; variant?: string; country?: string; netQuantity?: number; netUnit?: string;
  packCount?: number; rawExample?: string; gtin?: string; printedCode?: string };

const pendingReasons: Record<string, string> = {
  ChainUnknown: 'L’insegna dello scontrino non è nota.',
  AliasScopeMismatch: 'L’alias non vale per questo negozio, codice o data.',
  AmbiguousTarget: 'La riga corrisponde a più prodotti diversi.',
  CanonicalNotVerified: 'Il prodotto del catalogo non è più verificato.',
  WorkingDraftOpen: 'Lo scontrino ha una bozza aperta.',
  AlreadyResolvedDifferently: 'La riga è già collegata a un altro prodotto.',
};

const text = (form: FormData, key: string): string | null => {
  const value = String(form.get(key) ?? '').trim();
  return value ? value : null;
};
const num = (form: FormData, key: string): number | null => {
  const value = text(form, key);
  return value === null ? null : Number(value.replace(',', '.'));
};

@Component({
  selector: 'basket-proposals',
  imports: [DatePipe, PageHeader, StatusBadge, RouterLink],
  providers: [ReceiptClient, ProductDirectory],
  templateUrl: './proposals.html',
  styleUrls: ['../catalog/catalog-ui.css'],
})
export class Proposals {
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(ProductDirectory);
  protected readonly status = bundleStatus;
  protected readonly types = itemTypes;
  protected readonly curator = computed(() => !!this.session.principal()?.capabilities.includes('CatalogCurator'));
  protected readonly bundles = signal<ProposalBundleView[]>([]);
  protected readonly open = signal<string | null>(null);
  protected readonly creating = signal(false);
  protected readonly brands = signal<BrandView[]>([]);
  protected readonly chains = signal<RetailChainView[]>([]);
  protected readonly authorizations = signal<ContributionView[]>([]);
  protected readonly preview = signal<RelinkPreviewView | null>(null);
  protected readonly relinkBundle = signal<string | null>(null);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly result = signal<RelinkResultView | null>(null);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly catalogAuthorized = computed(() => this.authorizations().some(row => row.type === 'Catalog' && row.isAuthorized));
  protected readonly selectable = computed(() => this.preview()?.lines.filter(line => line.selectable) ?? []);

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.load());
    });
  }

  protected load(): Promise<void> {
    return this.run(async () => {
      const [bundles, authorizations] = await Promise.all([
        this.client.read(listProposalBundles({ ...this.client.options(), query: { limit: 50 } })),
        this.client.read(listContributionAuthorizations(this.client.options())),
      ]);
      this.bundles.set(bundles.data);
      this.authorizations.set(authorizations.data);
      // Collegamento diretto dalla riga dello scontrino: ?bundle=<id> apre la proposta indicata.
      const wanted = this.route.snapshot.queryParamMap.get('bundle');
      if (wanted && bundles.data.some(item => item.id === wanted)) this.open.set(wanted);
    });
  }

  protected async startCreate(): Promise<void> {
    this.creating.set(true);
    if (this.brands().length || this.chains().length) return;
    await this.run(async () => {
      const [brands, chains] = await Promise.all([
        this.client.read(listBrands({ ...this.client.options(), query: { limit: 100 } })),
        this.client.read(listRetailChains({ ...this.client.options(), query: { limit: 100 } })),
      ]);
      this.brands.set(brands.data);
      this.chains.set(chains.data);
    });
  }

  protected payload(item: ProposalItemView): Payload {
    return (item.payload ?? {}) as Payload;
  }

  protected title(item: ProposalItemView): string {
    const payload = this.payload(item);
    switch (item.type) {
      case 'ProductFormat': return payload.netQuantity != null ? `${payload.netQuantity} ${payload.netUnit ?? ''}`.trim() : `${payload.packCount} pezzi`;
      case 'ProductIdentifier': return payload.gtin ?? '';
      case 'GlobalReceiptAlias': return `«${payload.rawExample ?? ''}»`;
      default: return `${payload.name ?? ''}${payload.variant ? ` · ${payload.variant}` : ''}`;
    }
  }

  protected summary(bundle: ProposalBundleView): string {
    const product = bundle.items.find(item => item.type === 'CommercialProduct') ?? bundle.items[0];
    return product ? this.title(product) || this.types[product.type] || product.type : 'Proposta vuota';
  }

  private items(form: FormData): ProposalItemInput[] {
    const items: ProposalItemInput[] = [];
    const newBrand = text(form, 'brandName');
    const brandId = text(form, 'brandId');
    if (newBrand) items.push({ key: 'b', type: 'Brand', name: newBrand, country: text(form, 'brandCountry') });
    items.push({ key: 'p', type: 'CommercialProduct', name: text(form, 'name'), variant: text(form, 'variant'),
      ...(newBrand ? { brandKey: 'b' } : brandId ? { brandId } : {}) });
    if (num(form, 'net') !== null || num(form, 'packCount') !== null) {
      items.push({ key: 'f', type: 'ProductFormat', productKey: 'p', netQuantity: num(form, 'net'),
        netUnit: num(form, 'net') !== null ? text(form, 'netUnit') : null, packCount: num(form, 'packCount'),
        saleUnit: text(form, 'saleUnit') ?? 'pz', validFrom: text(form, 'validFrom') });
    }
    const example = text(form, 'alias');
    if (example) {
      items.push({ key: 'a', type: 'GlobalReceiptAlias', productKey: 'p', chainId: text(form, 'chainId'), rawExample: example,
        ...(items.some(item => item.key === 'f') ? { formatKey: 'f' } : {}) });
    }
    return items;
  }

  protected async create(event: Event, approve: boolean): Promise<void> {
    event.preventDefault();
    const element = (event.target as HTMLElement).closest('form');
    if (!element) return;
    const form = new FormData(element);
    const items = this.items(form);
    await this.run(async () => {
      if (approve) {
        await this.client.mutate(['approve-own', items], undefined,
          headers => proposeAndApproveContextually({ ...this.client.options(), headers, body: { items, mappings: null } }));
        this.notice.set('Proposta creata e approvata.');
      } else {
        const { data } = await this.client.mutate(['create', items], undefined,
          headers => createProposalBundle({ ...this.client.options(), headers, body: { items } }));
        this.open.set(data.id);
        this.notice.set('Proposta salvata come bozza. Inviala quando sei pronto.');
      }
      element.reset();
      this.creating.set(false);
      await this.reloadBundles();
    });
  }

  protected submit(bundle: ProposalBundleView): Promise<void> {
    return this.transition('submit', bundle, 'Proposta inviata ai curatori.', headers => submitProposalBundle({
      ...this.client.options(), headers, path: { id: bundle.id }, body: { expectedVersion: bundle.version } }));
  }

  protected withdraw(bundle: ProposalBundleView): Promise<void> {
    return this.transition('withdraw', bundle, 'Proposta ritirata.', headers => withdrawProposalBundle({
      ...this.client.options(), headers, path: { id: bundle.id }, body: { expectedVersion: bundle.version } }));
  }

  private transition(name: string, bundle: ProposalBundleView, success: string,
    request: (headers: Record<string, string>) => Promise<{ data?: unknown; error?: unknown; response?: Response }>): Promise<void> {
    return this.run(async () => {
      await this.client.mutate([name, bundle.id, bundle.version], undefined, request);
      await this.reloadBundles();
      this.notice.set(success);
    });
  }

  private async reloadBundles(): Promise<void> {
    this.bundles.set((await this.client.read(listProposalBundles({ ...this.client.options(), query: { limit: 50 } }))).data);
  }

  protected toggle(id: string): void {
    this.open.update(current => current === id ? null : id);
    this.relinkBundle.set(null);
    this.preview.set(null);
    this.result.set(null);
  }

  // Past receipts: an explicit, owner-only preview, then an explicit bulk action on the selected lines.
  protected openRelink(bundle: ProposalBundleView): Promise<void> {
    this.result.set(null);
    this.picked.set(new Set());
    this.relinkBundle.set(bundle.id);
    return this.run(async () => {
      const { data } = await this.client.read(previewProposalRelink({ ...this.client.options(), path: { id: bundle.id } }));
      this.preview.set(data);
      await this.directory.ensure(data.lines.flatMap(line => [line.currentProductId, line.targetProductId]));
    });
  }

  protected key(line: { receiptId: string; lineIdentityId: string }): string {
    return `${line.receiptId}:${line.lineIdentityId}`;
  }

  protected pick(line: { receiptId: string; lineIdentityId: string }, on: boolean): void {
    this.picked.update(current => {
      const next = new Set(current);
      if (on) next.add(this.key(line)); else next.delete(this.key(line));
      return next;
    });
  }

  protected pickAll(on: boolean): void {
    this.picked.set(on ? new Set(this.selectable().map(line => this.key(line))) : new Set());
  }

  protected reason(code: string | null): string {
    return code ? pendingReasons[code] ?? 'La riga richiede una verifica manuale.' : '';
  }

  protected relink(): Promise<void> {
    const id = this.relinkBundle();
    const preview = this.preview();
    if (!id || !preview) return Promise.resolve();
    const selections = this.selectable().filter(line => this.picked().has(this.key(line)))
      .map(line => ({ receiptId: line.receiptId, lineIdentityId: line.lineIdentityId, expectedRevisionId: line.revisionId }));
    if (!selections.length) return Promise.resolve();
    return this.run(async () => {
      const { data } = await this.client.mutate(['relink', id, selections], undefined,
        headers => relinkPublishedRevisions({ ...this.client.options(), headers, path: { id }, body: { selections } }));
      this.result.set(data);
      this.preview.set(null);
      this.notice.set(data.receipts.every(receipt => receipt.noOp)
        ? 'Nessuna modifica: le righe erano già aggiornate.' : 'Scontrini aggiornati con una nuova revisione. Importi e totali non cambiano.');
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
