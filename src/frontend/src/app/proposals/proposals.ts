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
import { ApiClient } from '../shared/api-client';
import { bundleStatus, explainProblem, itemTypes } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';
import { plural } from '../shared/plural';
import { describeStore } from '../shared/store-text';

/** Riferimento di una voce a un'altra: `key` dentro la stessa proposta, `id` a un record del catalogo. */
type Ref = { id?: string | null; key?: string | null } | null | undefined;
/** Payload salvato dal server (i prodotti e le famiglie usano `canonicalName`, le marche `name`). */
type Payload = {
  name?: string; canonicalName?: string; variant?: string | null; country?: string | null; aliases?: string[];
  synonyms?: string[]; brand?: Ref; merchandise?: Ref; product?: Ref; format?: Ref;
  netQuantity?: number | null; netUnit?: string | null; drainedQuantity?: number | null; drainedUnit?: string | null;
  packCount?: number | null; quantityPerPiece?: number | null; saleUnit?: string | null; validFrom?: string | null;
  validTo?: string | null; gtin?: string; rawExample?: string; printedCode?: string | null; chainId?: string | null;
  legalName?: string; vatNumber?: string | null; storeCode?: string | null; address?: string | null; city?: string | null;
  postalCode?: string | null; chain?: Ref; legalEntity?: Ref;
};
export interface Field { label: string; value: string; }
type Filter = 'open' | 'Approved' | 'Rejected' | 'Withdrawn' | 'all';
type Tone = 'neutral' | 'success' | 'warning' | 'error' | 'info';

const openStatuses = new Set(['Draft', 'Submitted', 'Conflicting']);
const tones: Record<string, Tone> = {
  Draft: 'neutral', Submitted: 'info', Approved: 'success', Rejected: 'error', Conflicting: 'warning', Withdrawn: 'neutral',
};
const itemStatus: Record<string, string> = {
  Draft: 'In bozza', Submitted: 'In revisione', Approved: 'Approvata', Rejected: 'Rifiutata', Conflicting: 'In conflitto',
  Withdrawn: 'Ritirata',
};

const pendingReasons: Record<string, string> = {
  ChainUnknown: 'L’insegna dello scontrino non è nota.',
  AliasScopeMismatch: 'L’alias non vale per questo punto vendita, codice o data.',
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
  providers: [ApiClient, ProductDirectory],
  templateUrl: './proposals.html',
  styleUrls: ['../catalog/catalog-ui.css', './proposals.css'],
})
export class Proposals {
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly client = inject(ApiClient);
  protected readonly directory = inject(ProductDirectory);
  protected readonly status = bundleStatus;
  protected readonly types = itemTypes;
  protected readonly plural = plural;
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
  protected readonly filter = signal<Filter>('open');
  protected readonly filters: { id: Filter; label: string }[] = [
    { id: 'open', label: 'Aperte' }, { id: 'Approved', label: 'Approvate' }, { id: 'Rejected', label: 'Rifiutate' },
    { id: 'Withdrawn', label: 'Ritirate' }, { id: 'all', label: 'Tutte' },
  ];
  protected readonly visible = computed(() => this.bundles().filter(bundle => this.matches(bundle, this.filter())));

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.load());
    });
  }

  protected load(): Promise<void> {
    return this.run(async () => {
      const [bundles, authorizations, brands, chains] = await Promise.all([
        this.client.read(listProposalBundles({ ...this.client.options(), query: { limit: 100 } })),
        this.client.read(listContributionAuthorizations(this.client.options())),
        this.client.read(listBrands({ ...this.client.options(), query: { limit: 100 } })),
        this.client.read(listRetailChains({ ...this.client.options(), query: { limit: 100 } })),
      ]);
      this.setBundles(bundles.data);
      this.authorizations.set(authorizations.data);
      this.brands.set(brands.data);
      this.chains.set(chains.data);
      // Collegamento diretto dalla riga dello scontrino: ?bundle=<id> apre la proposta indicata, anche se non è aperta.
      const wanted = this.route.snapshot.queryParamMap.get('bundle');
      const target = wanted ? bundles.data.find(item => item.id === wanted) : undefined;
      if (target) {
        this.open.set(target.id);
        if (!this.matches(target, this.filter())) this.filter.set('all');
      }
    });
  }

  /** Aggiorna l'elenco e carica i nomi dei prodotti del catalogo a cui le voci fanno riferimento. */
  private setBundles(bundles: ProposalBundleView[]): void {
    this.bundles.set(bundles);
    const ids = bundles.flatMap(bundle => bundle.items.map(item => this.payload(item).product?.id));
    void this.directory.ensure(ids);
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

  protected tone(status: string): Tone {
    return tones[status] ?? 'neutral';
  }

  protected itemState(status: string): string {
    return itemStatus[status] ?? status;
  }

  protected count(filter: Filter): number {
    return this.bundles().filter(bundle => this.matches(bundle, filter)).length;
  }

  private matches(bundle: ProposalBundleView, filter: Filter): boolean {
    return filter === 'all' || (filter === 'open' ? openStatuses.has(bundle.status) : bundle.status === filter);
  }

  /** Data ISO (aaaa-mm-gg) in formato italiano gg/mm/aaaa. */
  private static day(value: string | null | undefined): string {
    const match = value ? /^(\d{4})-(\d{2})-(\d{2})$/.exec(value) : null;
    return match ? `${match[3]}/${match[2]}/${match[1]}` : value ?? '';
  }

  private static amount(value: number | null | undefined, unit: string | null | undefined): string {
    return value == null ? '' : `${String(value).replace('.', ',')} ${unit ?? ''}`.trim();
  }

  /** Testo breve di una voce: nome per marche/prodotti/famiglie, quantità per i formati, testo stampato per gli alias. */
  protected title(item: ProposalItemView): string {
    const payload = this.payload(item);
    switch (item.type) {
      case 'ProductFormat': {
        const parts = [Proposals.amount(payload.netQuantity, payload.netUnit),
          payload.packCount != null ? plural(payload.packCount, 'pezzo', 'pezzi') : ''].filter(Boolean);
        return parts.join(' · ') || 'Formato';
      }
      case 'ProductIdentifier': return payload.gtin ?? '';
      case 'GlobalReceiptAlias': return `«${payload.rawExample ?? ''}»`;
      case 'NutritionProfile': return 'Valori nutrizionali';
      case 'RetailChain': return `${payload.name ?? ''}${payload.country ? ` (${payload.country})` : ''}`;
      case 'RetailerLegalEntity': return `${payload.legalName ?? payload.name ?? ''}${payload.vatNumber ? ` · P. IVA ${payload.vatNumber}` : ''}`;
      case 'Store': return describeStore(payload);
      default: {
        const name = payload.canonicalName ?? payload.name ?? '';
        return `${name}${payload.variant ? ` · ${payload.variant}` : ''}`;
      }
    }
  }

  /** Nome della voce o del record del catalogo a cui punta un riferimento. */
  private ref(bundle: ProposalBundleView, ref: Ref, kind: 'brand' | 'product' | 'merchandise' | 'format' | 'chain' | 'legal'): string {
    if (!ref) return '';
    if (ref.key) {
      const item = bundle.items.find(row => row.key === ref.key);
      return item ? this.title(item) : '';
    }
    if (!ref.id) return '';
    switch (kind) {
      case 'brand': return this.brands().find(brand => brand.id === ref.id)?.name ?? 'Marca del catalogo';
      case 'product': return this.directory.name(ref.id);
      case 'merchandise': return 'Famiglia del catalogo';
      case 'chain': return this.chains().find(chain => chain.id === ref.id)?.canonicalName ?? 'Insegna del catalogo';
      case 'legal': return 'Società del catalogo';
      default: return 'Formato del catalogo';
    }
  }

  protected summary(bundle: ProposalBundleView): string {
    const product = bundle.items.find(item => item.type === 'CommercialProduct');
    if (!product) {
      const store = bundle.items.find(item => item.type === 'Store');
      if (store) return `Punto vendita: ${[this.ref(bundle, this.payload(store).chain, 'chain'), this.title(store)].filter(Boolean).join(' · ')}`;
      const first = bundle.items[0];
      return first ? `${this.types[first.type] ?? first.type}: ${this.title(first)}` : 'Proposta vuota';
    }
    return this.title(product) || 'Prodotto senza nome';
  }

  /** Marca e formato del prodotto principale, per la riga di riepilogo. */
  protected subtitle(bundle: ProposalBundleView): string {
    if (bundle.items.some(item => item.type === 'Store' || item.type === 'RetailChain' || item.type === 'RetailerLegalEntity')) {
      return bundle.items.map(item => this.types[item.type] ?? item.type).join(', ');
    }
    const product = bundle.items.find(item => item.type === 'CommercialProduct');
    const format = bundle.items.find(item => item.type === 'ProductFormat');
    return [product ? this.ref(bundle, this.payload(product).brand, 'brand') : '', format ? this.title(format) : '']
      .filter(Boolean).join(' · ');
  }

  /** Scontrino da cui è nata la proposta (riga di scontrino come evidenza). */
  protected origin(bundle: ProposalBundleView): string | null {
    // Evidenza di una riga (id dello scontrino risolto dal server) oppure dell'intero scontrino (proposte di punti vendita).
    const item = bundle.items.find(row => row.evidenceReceiptId || (row.evidenceKind === 'Receipt' && row.evidenceId));
    return item?.evidenceReceiptId ?? (item?.evidenceKind === 'Receipt' ? item.evidenceId : null) ?? null;
  }

  /** Proposta approvata che riguarda un punto vendita: lo scontrino di origine può ora associarlo. */
  protected storeApproved(bundle: ProposalBundleView): boolean {
    return bundle.status === 'Approved' && bundle.items.some(item => item.type === 'Store');
  }

  /** Campi leggibili di una voce, con i riferimenti risolti in nomi. */
  protected fields(bundle: ProposalBundleView, item: ProposalItemView): Field[] {
    const p = this.payload(item);
    const rows: [string, string | null | undefined][] = [];
    switch (item.type) {
      case 'Brand':
        rows.push(['Nome', p.name], ['Paese', p.country], ['Altri nomi', p.aliases?.join(', ')]);
        break;
      case 'MerchandiseProduct':
        rows.push(['Nome', p.canonicalName ?? p.name], ['Sinonimi', p.synonyms?.join(', ')]);
        break;
      case 'CommercialProduct':
        rows.push(['Nome', p.canonicalName ?? p.name], ['Variante', p.variant],
          ['Marca', this.ref(bundle, p.brand, 'brand') || 'Nessuna'],
          ['Famiglia', this.ref(bundle, p.merchandise, 'merchandise') || 'Non indicata']);
        break;
      case 'ProductFormat':
        rows.push(['Prodotto', this.ref(bundle, p.product, 'product')], ['Quantità netta', Proposals.amount(p.netQuantity, p.netUnit)],
          ['Peso sgocciolato', Proposals.amount(p.drainedQuantity, p.drainedUnit)],
          ['Pezzi per confezione', p.packCount != null ? String(p.packCount) : ''],
          ['Quantità per pezzo', p.quantityPerPiece != null ? String(p.quantityPerPiece).replace('.', ',') : ''],
          ['Unità di vendita', p.saleUnit], ['Valido dal', Proposals.day(p.validFrom)], ['Valido fino al', Proposals.day(p.validTo)]);
        break;
      case 'ProductIdentifier':
        rows.push(['GTIN', p.gtin], ['Prodotto', this.ref(bundle, p.product, 'product')], ['Formato', this.ref(bundle, p.format, 'format')]);
        break;
      case 'GlobalReceiptAlias':
        rows.push(['Testo stampato', p.rawExample], ['Codice stampato', p.printedCode],
          ['Insegna', this.chains().find(chain => chain.id === p.chainId)?.canonicalName ?? (p.chainId ? 'Insegna del catalogo' : '')],
          ['Prodotto', this.ref(bundle, p.product, 'product')], ['Formato', this.ref(bundle, p.format, 'format')]);
        break;
      case 'RetailChain':
        rows.push(['Nome', p.name], ['Paese', p.country], ['Altri nomi', p.aliases?.join(', ')]);
        break;
      case 'RetailerLegalEntity':
        rows.push(['Ragione sociale', p.legalName ?? p.name], ['Partita IVA', p.vatNumber], ['Paese', p.country]);
        break;
      case 'Store':
        rows.push(['Insegna', this.ref(bundle, p.chain, 'chain')], ['Società', this.ref(bundle, p.legalEntity, 'legal')],
          ['Codice del punto vendita', p.storeCode], ['Indirizzo', p.address], ['Città', p.city], ['CAP', p.postalCode], ['Paese', p.country]);
        break;
      default:
        rows.push(['Prodotto', this.ref(bundle, p.product, 'product')]);
    }
    return rows.filter((row): row is [string, string] => !!row[1]).map(([label, value]) => ({ label, value }));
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
    this.setBundles((await this.client.read(listProposalBundles({ ...this.client.options(), query: { limit: 100 } }))).data);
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
