import { inject, Injectable, signal } from '@angular/core';
import { getCommercialProduct } from '../api/generated/sdk.gen';
import type { CommercialProductDetailView, ProductFormatView } from '../api/generated/types.gen';
import { ApiClient } from './api-client';
import { plural } from './plural';

/** Lazy, per-component cache of shared product details, so lists can show names instead of identifiers. */
@Injectable()
export class ProductDirectory {
  private readonly client = inject(ApiClient);
  private readonly pending = new Set<string>();
  readonly products = signal<ReadonlyMap<string, CommercialProductDetailView | null>>(new Map());

  async ensure(ids: Iterable<string | null | undefined>): Promise<void> {
    const wanted = [...new Set([...ids].filter((id): id is string => !!id))]
      .filter(id => !this.products().has(id) && !this.pending.has(id));
    wanted.forEach(id => this.pending.add(id));
    const loaded = await Promise.all(wanted.map(async id => {
      try { return [id, (await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id } }))).data] as const; }
      catch { return [id, null] as const; }
    }));
    if (!loaded.length) return;
    this.products.update(current => new Map([...current, ...loaded]));
    wanted.forEach(id => this.pending.delete(id));
  }

  detail(id: string | null | undefined): CommercialProductDetailView | null {
    return id ? this.products().get(id) ?? null : null;
  }

  name(id: string | null | undefined): string {
    if (!id) return '';
    const product = this.products().get(id);
    if (product === undefined) return 'Caricamento…';
    return product ? `${product.canonicalName}${product.variant ? ` · ${product.variant}` : ''}` : 'Prodotto non disponibile';
  }

  format(productId: string | null | undefined, formatId: string | null | undefined): string {
    if (!productId || !formatId) return '';
    const format = this.detail(productId)?.formats.find((row: ProductFormatView) => row.id === formatId);
    if (!format) return '';
    const parts = [format.netQuantity !== null ? `${format.netQuantity} ${format.netUnit ?? ''}`.trim() : '',
      format.packCount !== null ? plural(format.packCount, 'pezzo', 'pezzi') : ''].filter(Boolean);
    return parts.join(' · ') || 'Formato';
  }
}
