import { Component, DestroyRef, inject, output, signal } from '@angular/core';
import { IonIcon, IonProgressBar } from '@ionic/angular';
import { arrowDownOutline, arrowUpOutline, cameraOutline, imagesOutline, trashOutline } from 'ionicons/icons';
import { apiRequest } from '../api/client';
import { completeReceiptUpload, deleteApiV1ReceiptUploadsById, getApiV1ReceiptUploadsById,
  postApiV1ReceiptUploads, putApiV1ReceiptUploadsByIdPagesByPageIndex } from '../api/generated/sdk.gen';
import type { ReceiptMutationResponse } from '../api/generated/types.gen';
import { PageHeader } from '../shared/ui/page-header';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explain } from './receipt-problems';

interface Page { file: File; url: string; }
type Mode = 'Manual' | 'Ai';

/** Longer side below which a photo is likely a downscaled copy (screenshot, messaging app) rather than the camera original. */
const LOW_RESOLUTION_SIDE = 2400;

@Component({
  selector: 'receipt-capture',
  imports: [IonIcon, IonProgressBar, PageHeader],
  providers: [ApiClient],
  templateUrl: './receipt-capture.html',
  styles: `
    :host { display: block; min-width: 0; }
    .capture-actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); }
    .capture-actions ion-icon { font-size: 1.125rem; }
    .capture-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(min(100%, 13rem), 1fr));
      gap: var(--space-3);
      margin: var(--space-4) 0 0;
      padding: 0;
      list-style: none;
    }
    .capture-grid li { overflow: hidden; border: 1px solid var(--color-border); border-radius: var(--radius-md); }
    .capture-grid img { display: block; width: 100%; height: 11rem; object-fit: contain; background: var(--color-surface-subtle); }
    .capture-card { padding: var(--space-2); }
    .capture-card .capture-actions { margin-block-start: var(--space-1); }
    .capture-card .btn { min-width: var(--control-height); padding-inline: var(--space-2); }
    .capture-footer {
      margin-block-start: var(--space-4);
      padding-block-start: var(--space-4);
      border-block-start: 1px solid var(--color-border);
    }
    .capture-hint { margin: var(--space-3) 0 0; color: var(--color-text-secondary); }
    ion-progress-bar { --background: var(--color-surface-subtle); margin-block-end: var(--space-4); }
  `,
})
export class ReceiptCapture {
  private readonly client = inject(ApiClient);
  private transfer?: AbortController;
  private readonly urls = new Set<string>();
  private pending?: { mode: Mode; hashes: string[]; etag: string };
  protected readonly pages = signal<Page[]>([]);
  protected readonly stage = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly finalizing = signal(false);
  protected readonly progress = signal(0);
  protected readonly feedback = signal('');
  /** Non-blocking advice: a page whose longer side is small was probably resized or re-encoded before upload. */
  protected readonly lowResolution = signal(false);
  protected readonly mode = signal<Mode | null>(null);
  protected readonly icons = { arrowDownOutline, arrowUpOutline, cameraOutline, imagesOutline, trashOutline };
  readonly completed = output<ReceiptMutationResponse>();
  readonly closed = output<void>();

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.transfer?.abort();
      for (const url of this.urls) URL.revokeObjectURL(url);
      this.urls.clear();
      this.pages.set([]);
    });
  }

  protected pick(input: HTMLInputElement): void {
    const files = Array.from(input.files ?? []);
    input.value = '';
    if (this.busy() || this.stage()) return;
    this.feedback.set('');
    if (this.pages().length + files.length > 10) {
      this.feedback.set('Puoi caricare fino a 10 pagine.');
      return;
    }
    if (files.some(file => !['image/jpeg', 'image/png', 'image/webp'].includes(file.type))) {
      this.feedback.set('Scegli immagini JPEG, PNG o WebP.');
      return;
    }
    this.pages.update(pages => [...pages, ...files.map(file => {
      const url = URL.createObjectURL(file);
      this.urls.add(url);
      return { file, url };
    })]);
    void this.checkResolution(files);
  }

  private async checkResolution(files: File[]): Promise<void> {
    for (const file of files) {
      try {
        const bitmap = await createImageBitmap(file);
        const longest = Math.max(bitmap.width, bitmap.height);
        bitmap.close();
        if (longest < LOW_RESOLUTION_SIDE) {
          this.lowResolution.set(true);
          return;
        }
      } catch {
        // Only advice: an image the browser cannot decode here is still uploaded and checked by the server.
      }
    }
  }

  protected move(index: number, offset: number): void {
    const pages = [...this.pages()];
    const page = pages[index];
    const swap = pages[index + offset];
    if (!page || !swap || this.stage()) return;
    pages[index] = swap;
    pages[index + offset] = page;
    this.pages.set(pages);
  }

  protected remove(page: Page): void {
    this.pages.update(pages => pages.filter(item => item !== page));
    URL.revokeObjectURL(page.url);
    this.urls.delete(page.url);
    if (!this.pages().length) this.lowResolution.set(false);
  }

  protected async upload(mode: Mode): Promise<void> {
    if (this.busy() || !this.pages().length) return;
    this.busy.set(true);
    this.mode.set(mode);
    this.feedback.set('');
    const transfer = new AbortController();
    this.transfer = transfer;
    try {
      let uploadId = this.stage();
      if (uploadId === null) {
        const { location } = await this.client.mutate('open-upload', undefined,
          headers => postApiV1ReceiptUploads({ ...this.client.options(), headers, body: {} }));
        uploadId = location.split('/').at(-1) ?? '';
        if (!/^[a-f\d-]{36}$/i.test(uploadId)) throw new RequestFailed(0);
        this.stage.set(uploadId);
      }
      if (!this.pending) {
        const hashes: string[] = [];
        const path = { id: uploadId };
        const status = await this.client.read(getApiV1ReceiptUploadsById({ ...this.client.options(), path }));
        let etag = status.etag;
        for (const [pageIndex, page] of this.pages().entries()) {
          transfer.signal.throwIfAborted();
          const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', await page.file.arrayBuffer()));
          const hash = Array.from(digest, byte => byte.toString(16).padStart(2, '0')).join('');
          hashes.push(hash);
          if (!status.data.pages.some(item => Number(item.pageIndex) === pageIndex && item.sha256 === hash)) {
            ({ etag } = await this.client.mutate(undefined, etag,
              headers => putApiV1ReceiptUploadsByIdPagesByPageIndex({ ...apiRequest(transfer.signal, 120_000),
                headers, path: { ...path, pageIndex }, body: { file: page.file } })));
          }
          this.progress.set(pageIndex + 1);
        }
        transfer.signal.throwIfAborted();
        this.pending = { mode, etag, hashes };
      }
      const pending = this.pending;
      const body = { mode: pending.mode, pageHashes: pending.hashes, receipt: null };
      this.finalizing.set(true);
      const { data } = await this.client.mutate(['complete-upload', uploadId, pending.etag, body], pending.etag,
        headers => completeReceiptUpload({ ...this.client.options(), headers, path: { uploadId }, body }));
      this.completed.emit(data);
    } catch (error) {
      if (!transfer.signal.aborted) this.feedback.set(explain(error));
      if (error instanceof RequestFailed && error.status >= 400 && error.status < 500
        && error.code !== 'idempotency_in_progress') this.pending = undefined;
      if (!this.pending) this.mode.set(null);
    } finally {
      this.busy.set(false);
      this.finalizing.set(false);
      this.transfer = undefined;
    }
  }

  protected async cancel(): Promise<void> {
    if (this.busy()) {
      if (!this.pending) this.transfer?.abort();
      return;
    }
    const id = this.stage();
    if (id === null) { this.closed.emit(); return; }
    this.busy.set(true);
    this.feedback.set('');
    try {
      const path = { id };
      const { etag } = await this.client.read(getApiV1ReceiptUploadsById({ ...this.client.options(), path }));
      await this.client.mutate(undefined, etag,
        headers => deleteApiV1ReceiptUploadsById({ ...this.client.options(), headers, path }));
      this.resetStage();
    } catch (error) {
      if (error instanceof RequestFailed && (error.status === 404 || error.status === 410)) this.resetStage();
      else this.feedback.set(explain(error));
    } finally {
      this.busy.set(false);
    }
  }

  private resetStage(): void {
    this.pending = undefined;
    this.progress.set(0);
    this.stage.set(null);
    this.mode.set(null);
  }
}
