import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import {
  createNutritionCapture, createNutritionPhotoCapture, discardNutritionCapture, getCommercialProduct,
  getNutritionCapture, listContributionAuthorizations, listNutritionCaptures, searchCommercialProducts,
  submitNutritionCapture, updateNutritionCapture,
} from '../api/generated/sdk.gen';
import type {
  CommercialProductDetailView, CommercialProductView, NutritionCaptureView, NutritionDraftInput, NutritionWarning,
} from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { bundleStatus, explainProblem } from '../shared/problems';
import { ProductDirectory } from '../shared/product-directory';
import {
  describeWarning, NUTRIENTS, nutrientLabel, NutritionTable, QUALIFIERS, unitLabel,
} from '../shared/nutrition';

type Kind = 'Per100g' | 'Per100gDrained' | 'Per100ml' | 'Portion';
interface Row { nutrient: string; qualifier: string; value: string; bound: string; unit: string; originalText: string | null; }
interface Col { kind: Kind; quantity: string; unit: string; label: string; rows: Row[]; }
interface Photo { file: File; url: string; }
interface Editor {
  id: string | null; version: number | string | null; productId: string | null; proposalId: string | null;
  formatId: string | null; validFrom: string; cols: Col[]; locked: boolean;
}

const captureStatus: Record<string, string> = { Draft: 'Bozza', Submitted: 'Inviata', Discarded: 'Scartata' };
const kindLabels: Record<Kind, string> = {
  Per100g: 'Per 100 g', Per100gDrained: 'Per 100 g di prodotto sgocciolato', Per100ml: 'Per 100 ml', Portion: 'Per porzione',
};
/** Past this the page stops polling and offers a manual refresh or cancel: the job keeps running on the server. */
const pollLimitMs = 3 * 60_000;
const reopenable = new Set(['Draft', 'Rejected', 'Conflicting', 'Withdrawn']);
const coreCodes = NUTRIENTS.filter(nutrient => nutrient.core).map(nutrient => nutrient.code);

const row = (nutrient: string): Row => ({ nutrient, qualifier: 'Exact', value: '', bound: '', originalText: null,
  unit: NUTRIENTS.find(item => item.code === nutrient)?.units[0] ?? 'g' });
const column = (kind: Kind): Col => ({ kind, quantity: '', unit: 'g', label: '', rows: coreCodes.map(row) });
const decimal = (text: string): number | null => {
  const value = text.trim();
  return value ? Number(value.replace(',', '.')) : null;
};

@Component({
  selector: 'basket-nutrition',
  imports: [DatePipe, PageHeader, StatusBadge, RouterLink, NutritionTable],
  providers: [ReceiptClient, ProductDirectory],
  templateUrl: './nutrition.html',
  styleUrls: ['../catalog/catalog-ui.css', './nutrition.css'],
})
export class Nutrition {
  private readonly session = inject(Session);
  private readonly client = inject(ReceiptClient);
  protected readonly directory = inject(ProductDirectory);
  protected readonly nutrients = NUTRIENTS;
  protected readonly qualifiers = QUALIFIERS;
  protected readonly kinds = kindLabels;
  protected readonly unit = unitLabel;
  protected readonly nutrient = nutrientLabel;
  protected readonly numeric = Number;
  protected readonly warningText = describeWarning;
  protected readonly bundles = bundleStatus;
  protected readonly statusLabel = (status: string) => captureStatus[status] ?? status;
  protected readonly captures = signal<NutritionCaptureView[]>([]);
  protected readonly authorized = signal<boolean | null>(null);
  protected readonly editor = signal<Editor | null>(null);
  protected readonly warnings = signal<NutritionWarning[]>([]);
  protected readonly sentBases = signal<NutritionCaptureView['draft']['bases']>([]);
  protected readonly pickingProduct = signal(false);
  protected readonly results = signal<CommercialProductView[]>([]);
  protected readonly picked = signal<CommercialProductDetailView | null>(null);
  protected readonly photographing = signal(false);
  protected readonly photos = signal<Photo[]>([]);
  protected readonly selectedCapture = signal<NutritionCaptureView | null>(null);
  protected readonly extracting = computed(() => this.selectedCapture()?.extraction?.status === 'Processing');
  private uploadIdentity = crypto.randomUUID();
  private pollingSince: { id: string; at: number } | null = null;
  protected readonly pollTimedOut = signal(false);
  protected readonly confirmDiscard = signal(false);
  protected readonly dirty = signal(false);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly missingBases = computed(() => {
    const present = new Set(this.editor()?.cols.map(col => col.kind));
    return (Object.keys(kindLabels) as Kind[]).filter(kind => kind === 'Portion' || !present.has(kind));
  });
  protected readonly canSubmit = computed(() => {
    const editor = this.editor();
    return !!editor?.id && !!(editor.productId || editor.proposalId) && !editor.locked &&
      !this.extracting() && !this.dirty() && this.authorized() === true;
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this.clearPhotos());
    effect(() => {
      if (this.session.principal()) untracked(() => void this.load());
    });
    effect(onCleanup => {
      const capture = this.selectedCapture();
      if (capture?.extraction?.status !== 'Processing') { this.pollingSince = null; this.pollTimedOut.set(false); return; }
      if (this.pollingSince?.id !== capture.id) { this.pollingSince = { id: capture.id, at: Date.now() }; this.pollTimedOut.set(false); }
      if (Date.now() - this.pollingSince.at > pollLimitMs) { this.pollTimedOut.set(true); return; }
      const timer = window.setTimeout(() => void this.refreshExtraction(capture.id), 2500);
      onCleanup(() => window.clearTimeout(timer));
    });
  }

  protected load(): Promise<void> {
    return this.run(async () => {
      const [list, authorizations] = await Promise.all([
        this.client.read(listNutritionCaptures({ ...this.client.options(), query: { limit: 50 } })),
        this.client.read(listContributionAuthorizations(this.client.options())),
      ]);
      this.captures.set(list.data);
      this.authorized.set(authorizations.data.some(item => item.type === 'Nutrition' && item.isAuthorized));
      await this.directory.ensure(list.data.map(capture => capture.productId));
    });
  }

  // ---- List ------------------------------------------------------------------------------------------------------

  protected title(capture: NutritionCaptureView): string {
    return capture.productId ? this.directory.name(capture.productId)
      : capture.proposalId ? 'Prodotto in proposta' : 'Etichetta da associare';
  }

  protected formatText(capture: NutritionCaptureView): string {
    return this.directory.format(capture.productId, capture.formatId);
  }

  protected summary(capture: NutritionCaptureView): string {
    return capture.draft.bases.length ? `${capture.draft.bases.length} ${capture.draft.bases.length === 1 ? 'colonna' : 'colonne'}` : 'Tabella vuota';
  }

  protected newCapture(): void {
    this.reset();
    this.pickingProduct.set(true);
  }

  protected newPhotoCapture(): void {
    this.reset();
    this.photographing.set(true);
  }

  protected pickPhotos(input: HTMLInputElement): void {
    const files = Array.from(input.files ?? []);
    input.value = '';
    if (this.photos().length + files.length > 3) {
      this.feedback.set('Puoi aggiungere fino a tre foto della stessa etichetta.');
      return;
    }
    if (files.some(file => !['image/jpeg', 'image/png', 'image/webp'].includes(file.type))) {
      this.feedback.set('Scegli immagini JPEG, PNG o WebP.');
      return;
    }
    const allFiles = [...this.photos().map(photo => photo.file), ...files];
    if (files.some(file => file.size > 15 * 1024 ** 2) ||
        allFiles.reduce((total, file) => total + file.size, 0) > 24 * 1024 ** 2) {
      this.feedback.set('Il limite è di 15 MiB per foto e 24 MiB per tutte le foto.');
      return;
    }
    this.feedback.set('');
    this.photos.update(photos => [...photos, ...files.map(file => ({ file, url: URL.createObjectURL(file) }))]);
    this.uploadIdentity = crypto.randomUUID();
  }

  protected removePhoto(photo: Photo): void {
    URL.revokeObjectURL(photo.url);
    this.photos.update(photos => photos.filter(item => item !== photo));
    this.uploadIdentity = crypto.randomUUID();
  }

  protected movePhoto(index: number, step: -1 | 1): void {
    const target = index + step;
    if (target < 0 || target >= this.photos().length) return;
    this.photos.update(photos => {
      const next = [...photos];
      next.splice(target, 0, ...next.splice(index, 1));
      return next;
    });
    this.uploadIdentity = crypto.randomUUID();
  }

  /** Retry polling after the automatic wait ran out. */
  protected resumePolling(id: string): void {
    this.pollingSince = { id, at: Date.now() };
    this.pollTimedOut.set(false);
    void this.refreshExtraction(id);
  }

  private clearPhotos(): void {
    for (const photo of this.photos()) URL.revokeObjectURL(photo.url);
    this.photos.set([]);
    this.uploadIdentity = crypto.randomUUID();
  }

  protected uploadPhotos(): Promise<void> {
    const files = this.photos().map(photo => photo.file);
    if (!files.length) return Promise.resolve();
    return this.run(async () => {
      const { data } = await this.client.mutate(['nutrition-photo', this.uploadIdentity], undefined,
        headers => createNutritionPhotoCapture({ ...this.client.options(120_000), headers, body: { file: files } }));
      this.reset();
      this.setEditor(data);
      await this.reloadList();
    });
  }

  protected imageUrl(captureId: string, imageId: string): string {
    return `/api/v1/nutrition/captures/${encodeURIComponent(captureId)}/images/${encodeURIComponent(imageId)}`;
  }

  protected async refreshExtraction(id: string): Promise<void> {
    try {
      const { data } = await this.client.read(getNutritionCapture({ ...this.client.options(), path: { id } }));
      if (this.selectedCapture()?.id !== id) return;
      this.feedback.set('');
      this.setEditor(data);
      this.captures.update(items => items.map(item => item.id === id ? data : item));
    } catch (error) {
      if (this.selectedCapture()?.id === id) this.feedback.set(explainProblem(error));
    }
  }

  protected open(capture: NutritionCaptureView): void {
    this.reset();
    void this.directory.ensure([capture.productId]).then(() => this.loadFormats(capture.productId));
    this.setEditor(capture);
  }

  private reset(): void {
    this.editor.set(null);
    this.selectedCapture.set(null);
    this.photographing.set(false);
    this.clearPhotos();
    this.warnings.set([]);
    this.picked.set(null);
    this.results.set([]);
    this.pickingProduct.set(false);
    this.confirmDiscard.set(false);
    this.dirty.set(false);
    this.feedback.set('');
    this.notice.set('');
  }

  protected close(): void {
    this.reset();
  }

  // ---- Product choice --------------------------------------------------------------------------------------------

  protected searchProducts(event: Event): Promise<void> {
    event.preventDefault();
    const q = String(new FormData(event.target as HTMLFormElement).get('q') ?? '').trim();
    if (!q) return Promise.resolve();
    return this.run(async () => {
      this.results.set((await this.client.read(searchCommercialProducts({ ...this.client.options(), query: { q, limit: 20 } }))).data);
    });
  }

  protected pickProduct(product: CommercialProductView): Promise<void> {
    return this.run(async () => {
      this.picked.set((await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: product.id } }))).data);
      this.results.set([]);
    });
  }

  private async loadFormats(productId: string | null): Promise<void> {
    if (!productId || this.picked()?.id === productId) return;
    try {
      this.picked.set((await this.client.read(getCommercialProduct({ ...this.client.options(), path: { id: productId } }))).data);
    } catch { /* The format selector is optional: the capture is still editable without it. */ }
  }

  protected formats = computed(() => (this.picked()?.formats ?? []).filter(format => format.status === 'Verified'));

  protected formatLabel(format: { netQuantity: number | string | null; netUnit: string | null; version: number | string }): string {
    return `v${format.version} · ${format.netQuantity !== null ? `${format.netQuantity} ${format.netUnit ?? ''}`.trim() : 'formato'}`;
  }

  protected startEditing(): void {
    const product = this.picked();
    if (!product) return;
    this.pickingProduct.set(false);
    if (this.editor()?.id) {
      this.edit(editor => ({ ...editor, productId: product.id }));
      void this.directory.ensure([product.id]);
      return;
    }
    this.editor.set({ id: null, version: null, productId: product.id, proposalId: null, formatId: null, validFrom: '',
      cols: [column('Per100g')], locked: false });
    this.dirty.set(true);
    void this.directory.ensure([product.id]);
  }

  // ---- Editing ---------------------------------------------------------------------------------------------------

  private setEditor(capture: NutritionCaptureView): void {
    this.selectedCapture.set(capture);
    const reusable = reopenable.has(capture.bundleStatus ?? '');
    this.editor.set({
      id: capture.id, version: capture.version, productId: capture.productId, proposalId: capture.proposalId,
      formatId: capture.formatId, validFrom: capture.draft.validFrom ?? '',
      locked: capture.status === 'Discarded' || (capture.status === 'Submitted' && !reusable),
      cols: capture.draft.bases.map(basis => ({
        kind: basis.kind, quantity: basis.baseQuantity === null ? '' : String(basis.baseQuantity), unit: basis.baseUnit ?? 'g',
        label: basis.label ?? '',
        rows: basis.values.map(value => ({ nutrient: value.nutrient, qualifier: value.qualifier, unit: value.unit,
          value: value.value === null ? '' : String(value.value), bound: value.bound === null ? '' : String(value.bound),
          originalText: value.originalText })),
      })),
    });
    this.warnings.set(capture.warnings);
    this.sentBases.set(this.editor()?.locked ? capture.draft.bases : []);
    this.dirty.set(false);
  }

  protected associateProduct(): void {
    this.results.set([]);
    this.picked.set(null);
    this.pickingProduct.set(true);
  }

  protected cancelAssociation(): void {
    this.pickingProduct.set(false);
    this.results.set([]);
    this.picked.set(null);
  }

  private edit(change: (editor: Editor) => Editor): void {
    this.editor.update(current => current ? change(current) : current);
    this.dirty.set(true);
  }

  protected setMeta(key: 'validFrom' | 'formatId', value: string): void {
    this.edit(editor => ({ ...editor, [key]: key === 'formatId' ? value || null : value }));
  }

  protected setCol(index: number, key: 'quantity' | 'unit' | 'label', value: string): void {
    this.edit(editor => ({ ...editor, cols: editor.cols.map((col, i) => i === index ? { ...col, [key]: value } : col) }));
  }

  protected setRow(colIndex: number, rowIndex: number, key: keyof Row, value: string): void {
    this.edit(editor => ({ ...editor, cols: editor.cols.map((col, i) => i !== colIndex ? col : {
      ...col, rows: col.rows.map((item, j) => {
        if (j !== rowIndex) return item;
        const next = { ...item, [key]: value };
        if (key === 'qualifier') {
          if (value !== 'Exact') next.value = '';
          if (value !== 'LessThan') next.bound = '';
        }
        return next;
      }) }) }));
  }

  protected addBasis(kind: string): void {
    if (!kind) return;
    this.edit(editor => ({ ...editor, cols: [...editor.cols, column(kind as Kind)] }));
  }

  protected removeBasis(index: number): void {
    this.edit(editor => ({ ...editor, cols: editor.cols.filter((_, i) => i !== index) }));
  }

  protected addRow(colIndex: number, nutrient: string): void {
    if (!nutrient) return;
    this.edit(editor => ({ ...editor, cols: editor.cols.map((col, i) => i === colIndex ? { ...col, rows: [...col.rows, row(nutrient)] } : col) }));
  }

  protected removeRow(colIndex: number, rowIndex: number): void {
    this.edit(editor => ({ ...editor, cols: editor.cols.map((col, i) => i === colIndex
      ? { ...col, rows: col.rows.filter((_, j) => j !== rowIndex) } : col) }));
  }

  protected unusedNutrients(col: Col) {
    const used = new Set(col.rows.map(item => item.nutrient));
    return NUTRIENTS.filter(item => !used.has(item.code));
  }

  protected unitsOf(nutrient: string): string[] {
    return NUTRIENTS.find(item => item.code === nutrient)?.units ?? ['g'];
  }

  /** A blank «Valore» is a value that is not printed: it is left out, never sent as zero. */
  private draftInput(editor: Editor): NutritionDraftInput {
    return {
      validFrom: editor.validFrom || null,
      bases: editor.cols.map(col => ({
        kind: col.kind,
        baseQuantity: col.kind === 'Portion' ? decimal(col.quantity) : null,
        baseUnit: col.kind === 'Portion' && decimal(col.quantity) !== null ? col.unit : null,
        label: col.kind === 'Portion' ? col.label.trim() || null : null,
        values: col.rows.filter(item => item.qualifier !== 'Exact' || item.value.trim() !== '').map(item => ({
          nutrient: item.nutrient, qualifier: item.qualifier, unit: item.unit,
          value: item.qualifier === 'Exact' ? decimal(item.value) : null,
          bound: item.qualifier === 'LessThan' ? decimal(item.bound) : null, originalText: item.originalText,
        })),
      })),
    };
  }

  protected save(): Promise<void> {
    const editor = this.editor();
    if (!editor || editor.locked || this.extracting()) return Promise.resolve();
    const draft = this.draftInput(editor);
    return this.run(async () => {
      const saved = editor.id
        ? (await this.client.mutate(['nutrition-update', editor.id, editor.version, editor.productId, editor.formatId, draft], undefined,
          headers => updateNutritionCapture({ ...this.client.options(), headers, path: { id: editor.id! },
            body: { expectedVersion: editor.version, productId: editor.productId, formatId: editor.formatId, draft } }))).data
        : (await this.client.mutate(['nutrition-create', editor.productId, editor.formatId, draft], undefined,
          headers => createNutritionCapture({ ...this.client.options(), headers,
            body: { productId: editor.productId, proposalId: editor.proposalId, formatId: editor.formatId, draft } }))).data;
      this.setEditor(saved);
      await this.reloadList();
      this.notice.set(saved.warnings.length ? 'Salvato. Controlla le segnalazioni qui sotto.' : 'Bozza salvata.');
    });
  }

  protected submit(): Promise<void> {
    const editor = this.editor();
    if (!editor?.id || !this.canSubmit()) return Promise.resolve();
    const id = editor.id;
    return this.run(async () => {
      const { data } = await this.client.mutate(['nutrition-submit', id, editor.version], undefined,
        headers => submitNutritionCapture({ ...this.client.options(), headers, path: { id },
          body: { expectedVersion: editor.version } }));
      this.setEditor(data);
      await this.reloadList();
      this.notice.set('Inviata ai curatori. I valori entreranno nel catalogo dopo l’approvazione.');
    });
  }

  protected discard(): Promise<void> {
    const editor = this.editor();
    if (!editor?.id) { this.reset(); return Promise.resolve(); }
    const id = editor.id;
    return this.run(async () => {
      await this.client.mutate(['nutrition-discard', id], undefined,
        headers => discardNutritionCapture({ ...this.client.options(), headers, path: { id } }));
      this.reset();
      await this.reloadList();
      this.notice.set('Tabella scartata.');
    });
  }

  private async reloadList(): Promise<void> {
    const list = (await this.client.read(listNutritionCaptures({ ...this.client.options(), query: { limit: 50 } }))).data;
    this.captures.set(list);
    await this.directory.ensure(list.map(capture => capture.productId));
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
