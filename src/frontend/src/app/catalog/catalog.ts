import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { Session } from '../auth/session';
import {
  createBrand, createCommercialProduct, createMerchandiseCategory, createMerchandiseProduct, createProductFormat,
  createProductIdentifier, getCommercialProduct, getProductNutrition, listBrands, listMerchandiseCategories, listMerchandiseProducts,
  mergeCommercialProduct, searchCommercialProducts,
} from '../api/generated/sdk.gen';
import type {
  BrandView, CategoryNodeView, CommercialProductDetailView, CommercialProductView, MerchandiseProductView,
  NutritionProfileView,
} from '../api/generated/types.gen';
import { ReceiptClient, RequestFailed } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';
import { NutritionTable } from '../shared/nutrition';

type Tab = 'prodotti' | 'marche' | 'tassonomia' | 'curatela';
type Row = { category: CategoryNodeView; depth: number };

const statusLabels: Record<string, string> = {
  Verified: 'Verificato', Proposed: 'Proposta', Conflicting: 'In conflitto', Rejected: 'Rifiutato', Deprecated: 'Obsoleto',
};
const problemMessages: Record<string, string> = {
  invalid_gtin: 'Il GTIN non è valido: controlla le cifre e la cifra di controllo.',
  reference_not_verified: 'Un riferimento (marca, categoria o prodotto) non è ancora verificato. Crea la voce come Proposta oppure verifica prima il riferimento.',
  format_product_mismatch: 'Il formato scelto non appartiene a questo prodotto.',
  invalid_unit: 'Unità non valida: usa solo lettere minuscole (g, kg, ml, l, pz).',
  category_cycle: 'Lo spostamento creerebbe un ciclo nella tassonomia.',
};
const statusMessages: Record<number, string> = {
  0: 'Connessione interrotta. Puoi riprovare.',
  401: 'Sessione scaduta. Accedi di nuovo.',
  403: 'Non hai i permessi per questa operazione.',
  404: 'Elemento non trovato.',
  409: 'Esiste già una voce in conflitto (nome, GTIN o formato duplicato).',
  422: 'Dati non validi: controlla i campi e i riferimenti.',
  503: 'Servizio temporaneamente non disponibile. Puoi riprovare.',
};

export function explainCatalog(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  return problemMessages[error.code] ?? (error.code ? explainProblem(error) : statusMessages[error.status]) ?? 'Operazione non riuscita. Puoi riprovare.';
}

function flatten(nodes: CategoryNodeView[], depth = 0): Row[] {
  return nodes.flatMap(category => [{ category, depth }, ...flatten(category.children, depth + 1)]);
}

const text = (form: FormData, key: string): string | null => {
  const value = String(form.get(key) ?? '').trim();
  return value ? value : null;
};
const list = (form: FormData, key: string): string[] | null => {
  const items = (text(form, key) ?? '').split(',').map(item => item.trim()).filter(Boolean);
  return items.length ? items : null;
};
const num = (form: FormData, key: string): number | null => {
  const value = text(form, key);
  return value === null ? null : Number(value.replace(',', '.'));
};

@Component({
  selector: 'basket-catalog',
  imports: [IonButton, RouterLink, NutritionTable],
  providers: [ReceiptClient],
  templateUrl: './catalog.html',
  styleUrls: ['../receipts/receipts.css', './catalog.css'],
})
export class Catalog {
  private readonly session = inject(Session);
  private readonly client = inject(ReceiptClient);
  protected readonly status = (value: string) => statusLabels[value] ?? value;
  protected readonly curator = computed(() => !!this.session.principal()?.capabilities.includes('CatalogCurator'));
  protected readonly tab = signal<Tab>('prodotti');
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly products = signal<CommercialProductView[]>([]);
  protected readonly searched = signal(false);
  protected readonly detail = signal<CommercialProductDetailView | null>(null);
  protected readonly nutrition = signal<NutritionProfileView[] | null>(null);
  protected readonly nutritionHistory = signal(false);
  protected readonly nutritionFailed = signal(false);
  protected readonly brands = signal<BrandView[]>([]);
  protected readonly tree = signal<CategoryNodeView[]>([]);
  protected readonly rows = computed(() => flatten(this.tree()));
  protected readonly merchandise = signal<MerchandiseProductView[]>([]);
  protected readonly openCategory = signal<string | null>(null);
  protected readonly categoryProducts = signal<MerchandiseProductView[]>([]);
  protected readonly mergeOpen = signal(false);
  protected readonly mergeResults = signal<CommercialProductView[]>([]);
  protected readonly mergeTarget = signal<{ id: string; name: string; version: number | string } | null>(null);
  protected readonly brandName = (id: string | null) => this.brands().find(brand => brand.id === id)?.name ?? '';

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.reference());
    });
  }

  protected show(tab: Tab): void {
    this.tab.set(tab);
    this.feedback.set('');
    this.notice.set('');
  }

  private async run(action: () => Promise<void>, success = ''): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    try {
      await action();
      this.notice.set(success);
      return true;
    } catch (error) {
      this.feedback.set(explainCatalog(error));
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  protected reference(): Promise<boolean> {
    return this.run(() => this.loadReference());
  }

  private async loadReference(): Promise<void> {
    const includeProposed = this.curator();
    const [brands, tree, merchandise] = await Promise.all([
      this.client.read(listBrands({ ...this.client.options(), query: { limit: 100, includeProposed } })),
      this.client.read(listMerchandiseCategories({ ...this.client.options(), query: { includeProposed } })),
      this.client.read(listMerchandiseProducts({ ...this.client.options(), query: { limit: 100, includeProposed } })),
    ]);
    this.brands.set(brands.data);
    this.tree.set(tree.data);
    this.merchandise.set(merchandise.data);
  }

  protected search(event: Event): Promise<boolean> {
    event.preventDefault();
    const form = new FormData(event.target as HTMLFormElement);
    const q = text(form, 'q') ?? undefined;
    const gtin = text(form, 'gtin') ?? undefined;
    return this.run(async () => {
      const { data } = await this.client.read(searchCommercialProducts({
        ...this.client.options(), query: { q, gtin, limit: 50, includeProposed: this.curator() } }));
      this.products.set(data);
      this.searched.set(true);
    });
  }

  protected async searchBrands(event: Event): Promise<void> {
    event.preventDefault();
    const q = text(new FormData(event.target as HTMLFormElement), 'q') ?? undefined;
    await this.run(async () => {
      const { data } = await this.client.read(listBrands({
        ...this.client.options(), query: { q, limit: 100, includeProposed: this.curator() } }));
      this.brands.set(data);
    });
  }

  protected openProduct(id: string): Promise<boolean> {
    return this.run(async () => {
      const { data } = await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id } }));
      this.detail.set(data);
      this.nutritionHistory.set(false);
      await this.loadNutrition(data.id);
    });
  }

  // Approved global nutrition profiles. A failure here must not hide the product itself.
  private async loadNutrition(id: string): Promise<void> {
    this.nutrition.set(null);
    this.nutritionFailed.set(false);
    try {
      const { data } = await this.client.read(getProductNutrition({ ...this.client.options(), path: { id },
        query: { includeHistory: this.nutritionHistory() } }));
      this.nutrition.set(data);
    } catch (error) {
      if (error instanceof RequestFailed && error.status === 401) throw error;
      this.nutritionFailed.set(true);
    }
  }

  protected toggleHistory(): Promise<boolean> {
    const product = this.detail();
    if (!product) return Promise.resolve(false);
    this.nutritionHistory.update(value => !value);
    return this.run(() => this.loadNutrition(product.id));
  }

  protected formatName(product: CommercialProductDetailView, formatId: string | null): string {
    if (!formatId) return 'Tutti i formati';
    const format = product.formats.find(row => row.id === formatId);
    return format ? `Formato ${this.quantity(format.netQuantity, format.netUnit)}` : 'Formato';
  }

  // Curator-only merge of the open product into a survivor, with the expected global versions of both records.
  protected searchMerge(event: Event): Promise<boolean> {
    event.preventDefault();
    const q = text(new FormData(event.target as HTMLFormElement), 'q') ?? undefined;
    const self = this.detail()?.id;
    return this.run(async () => {
      const { data } = await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 10 } }));
      this.mergeResults.set(data.filter(row => row.id !== self));
    });
  }

  protected pickMerge(row: CommercialProductView): Promise<boolean> {
    return this.run(async () => {
      const { data } = await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: row.id } }));
      this.mergeTarget.set({ id: data.id, name: row.canonicalName, version: data.version ?? 1 });
    });
  }

  protected closeMerge(): void {
    this.mergeOpen.set(false);
    this.mergeResults.set([]);
    this.mergeTarget.set(null);
  }

  protected confirmMerge(): Promise<boolean> {
    const product = this.detail();
    const target = this.mergeTarget();
    if (!product || !target) return Promise.resolve(false);
    return this.run(async () => {
      const body = { intoProductId: target.id, expectedVersion: product.version ?? 1, expectedIntoVersion: target.version };
      const { data } = await this.client.mutate(['merge', product.id, body], undefined,
        headers => mergeCommercialProduct({ ...this.client.options(), headers, path: { id: product.id }, body }));
      this.closeMerge();
      await this.refresh(data.terminalId);
    }, 'Prodotti uniti: le ricerche ora indicano il prodotto principale; lo storico degli scontrini non cambia.');
  }

  protected async toggleCategory(id: string): Promise<void> {
    if (this.openCategory() === id) { this.openCategory.set(null); return; }
    this.openCategory.set(id);
    this.categoryProducts.set([]);
    await this.run(async () => {
      const { data } = await this.client.read(listMerchandiseProducts({
        ...this.client.options(), query: { categoryId: id, limit: 100, includeProposed: this.curator() } }));
      this.categoryProducts.set(data);
    });
  }

  protected quantity(value: number | string | null, unit: string | null): string {
    return value === null || value === undefined ? '—' : `${value} ${unit ?? ''}`.trim();
  }

  // Curator writes (CatalogCurator). The backend enforces the capability again.
  protected create(kind: 'brand' | 'category' | 'merchandise' | 'product', event: Event): Promise<boolean> {
    event.preventDefault();
    const element = event.target as HTMLFormElement;
    const form = new FormData(element);
    const status = text(form, 'status');
    return this.run(async () => {
      switch (kind) {
        case 'brand':
          await this.client.mutate(undefined, undefined, headers => createBrand({ ...this.client.options(), headers,
            body: { name: text(form, 'name'), country: text(form, 'country'), aliases: list(form, 'aliases'), status } }));
          break;
        case 'category':
          await this.client.mutate(undefined, undefined, headers => createMerchandiseCategory({ ...this.client.options(), headers,
            body: { parentId: text(form, 'parentId'), name: text(form, 'name'), slug: text(form, 'slug'),
              synonyms: list(form, 'synonyms'), status } }));
          break;
        case 'merchandise':
          await this.client.mutate(undefined, undefined, headers => createMerchandiseProduct({ ...this.client.options(), headers,
            body: { categoryId: text(form, 'categoryId') ?? '', canonicalName: text(form, 'name'),
              synonyms: list(form, 'synonyms'), preferredComparisonBasis: text(form, 'basis'), status } }));
          break;
        case 'product':
          await this.client.mutate(undefined, undefined, headers => createCommercialProduct({ ...this.client.options(), headers,
            body: { canonicalName: text(form, 'name'), merchandiseProductId: text(form, 'merchandiseProductId'),
              brandId: text(form, 'brandId'), variant: text(form, 'variant'), status } }));
          break;
      }
      element.reset();
      await this.loadReference();
    }, 'Salvato.');
  }

  protected createFormat(event: Event): Promise<boolean> {
    event.preventDefault();
    const element = event.target as HTMLFormElement;
    const form = new FormData(element);
    const product = this.detail();
    if (!product) return Promise.resolve(false);
    return this.run(async () => {
      await this.client.mutate(undefined, undefined, headers => createProductFormat({ ...this.client.options(), headers,
        path: { id: product.id }, body: {
          netQuantity: num(form, 'net'), netUnit: text(form, 'netUnit'), drainedQuantity: num(form, 'drained'),
          drainedUnit: text(form, 'drainedUnit'), packCount: num(form, 'packCount'), quantityPerPiece: null,
          saleUnit: text(form, 'saleUnit'), validFrom: text(form, 'validFrom'),
          supersedesFormatId: text(form, 'supersedes'), status: text(form, 'status') } }));
      element.reset();
      await this.refresh(product.id);
    }, 'Formato salvato.');
  }

  protected createIdentifier(event: Event): Promise<boolean> {
    event.preventDefault();
    const element = event.target as HTMLFormElement;
    const form = new FormData(element);
    const product = this.detail();
    if (!product) return Promise.resolve(false);
    return this.run(async () => {
      await this.client.mutate(undefined, undefined, headers => createProductIdentifier({ ...this.client.options(), headers,
        path: { id: product.id }, body: { formatId: text(form, 'formatId'), gtin: text(form, 'gtin'),
          validFrom: text(form, 'validFrom'), validTo: null, status: text(form, 'status') } }));
      element.reset();
      await this.refresh(product.id);
    }, 'GTIN salvato.');
  }

  private async refresh(id: string): Promise<void> {
    const { data } = await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id } }));
    this.detail.set(data);
  }
}
