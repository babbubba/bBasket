import { Component, DestroyRef, inject, output, signal } from '@angular/core';
import { IonButton, IonProgressBar } from '@ionic/angular';
import { apiRequest } from '../api/client';
import { completeReceiptUpload, deleteApiV1ReceiptUploadsById, getApiV1ReceiptUploadsById,
  postApiV1ReceiptUploads, putApiV1ReceiptUploadsByIdPagesByPageIndex } from '../api/generated/sdk.gen';
import type { ReceiptMutationResponse } from '../api/generated/types.gen';
import { explain, ReceiptClient, RequestFailed } from './receipt-client';

interface Page { file: File; url: string; }
type Mode = 'Manual' | 'Ai';

@Component({
  selector: 'receipt-capture',
  imports: [IonButton, IonProgressBar],
  providers: [ReceiptClient],
  templateUrl: './receipt-capture.html',
  styleUrl: './receipts.css',
})
export class ReceiptCapture {
  private readonly client = inject(ReceiptClient);
  private transfer?: AbortController;
  private readonly urls = new Set<string>();
  private pending?: { mode: Mode; hashes: string[]; etag: string };
  protected readonly pages = signal<Page[]>([]);
  protected readonly stage = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly finalizing = signal(false);
  protected readonly progress = signal(0);
  protected readonly feedback = signal('');
  protected readonly mode = signal<Mode | null>(null);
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
