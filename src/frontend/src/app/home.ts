import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { IonButton } from '@ionic/angular';
import { Session } from './auth/session';
import { createManualReceipt, listReceipts } from './api/generated/sdk.gen';
import type { ReceiptDraftInput, ReceiptListItem, ReceiptMutationResponse } from './api/generated/types.gen';
import { ReceiptClient, explain } from './receipts/receipt-client';
import { ReceiptCapture } from './receipts/receipt-capture';
import { ReceiptDetail } from './receipts/receipt-detail';

@Component({
  selector: 'basket-home',
  imports: [DatePipe, IonButton, RouterLink, ReceiptCapture, ReceiptDetail],
  providers: [ReceiptClient],
  templateUrl: './home.html',
  styleUrl: './receipts/receipts.css',
})
export class Home {
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly client = inject(ReceiptClient);
  private readonly route = inject(ActivatedRoute);
  protected readonly query = toSignal(this.route.queryParamMap, { requireSync: true });
  protected readonly active = this.session.principal;
  protected readonly aiAdmin = computed(() => !!this.active()?.capabilities.includes('AiConfigurationAdmin'));
  protected readonly curator = computed(() => !!this.active()?.capabilities.includes('CatalogCurator'));
  protected readonly receipts = signal<ReceiptListItem[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly capturing = signal(false);

  constructor() {
    effect(() => {
      if (this.active() && !this.query().get('scontrino')) untracked(() => void this.load());
    });
  }

  protected async load(append = false): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    try {
      const cursor = append ? this.next() ?? undefined : undefined;
      const { data } = await this.client.read(listReceipts({ ...this.client.options(), query: { limit: 20, cursor } }));
      this.receipts.update(items => append ? [...items, ...data.items] : data.items);
      this.next.set(data.nextCursor);
    } catch (error) {
      this.feedback.set(explain(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async manual(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    try {
      const body: ReceiptDraftInput = { header: null, lines: null };
      const { data } = await this.client.mutate('manual', undefined,
        headers => createManualReceipt({ ...this.client.options(), headers, body }));
      await this.open(data);
    } catch (error) {
      this.feedback.set(explain(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async open(receipt: ReceiptMutationResponse): Promise<void> {
    this.capturing.set(false);
    await this.router.navigate([], { relativeTo: this.route, queryParams: { scontrino: receipt.receiptId, job: receipt.jobId } });
  }

  protected async back(): Promise<void> {
    await this.router.navigateByUrl('/');
  }

  protected async leave(): Promise<void> {
    const completion = this.session.signOut();
    this.receipts.set([]);
    this.next.set(null);
    this.capturing.set(false);
    await this.router.navigateByUrl('/accedi', { replaceUrl: true });
    await completion;
  }
}
