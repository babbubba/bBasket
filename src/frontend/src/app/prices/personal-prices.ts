import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { listPersonalPrices } from '../api/generated/sdk.gen';
import type { ListPersonalPricesData, PersonalFormatView, PersonalPriceView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { basisUnit, decimal, historicFormat, price } from './price-display';

type Filters = NonNullable<ListPersonalPricesData['query']>;

@Component({
  imports: [DatePipe, NgTemplateOutlet, RouterLink, EmptyState, PageHeader, StatusBadge],
  providers: [ReceiptClient],
  templateUrl: './personal-prices.html',
  styleUrl: './prices.css',
})
export class PersonalPrices {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private filters: Filters = { currency: 'EUR', limit: 25 };
  protected readonly principal = this.session.principal;
  protected readonly rows = signal<PersonalPriceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly decimal = decimal;
  protected readonly price = price;
  protected readonly basisUnit = basisUnit;

  constructor() {
    effect(() => {
      const owner = this.principal()?.workspaceId;
      untracked(() => {
        this.rows.set([]);
        this.next.set(null);
        if (owner) void this.load();
      });
    });
  }

  protected async search(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    const form = new FormData(event.target as HTMLFormElement);
    const from = String(form.get('from') ?? '') || undefined;
    const to = String(form.get('to') ?? '') || undefined;
    if (from && to && from > to) {
      this.feedback.set('La data finale deve coincidere o seguire quella iniziale.');
      return;
    }
    this.filters = { from, to, q: String(form.get('q') ?? '').trim() || undefined,
      currency: String(form.get('currency') ?? '').trim().toUpperCase(), limit: 25 };
    await this.load();
  }

  protected async load(append = false): Promise<void> {
    const owner = this.principal()?.workspaceId;
    if (!owner || this.busy()) return;
    const cursor = append ? this.next() ?? undefined : undefined;
    this.busy.set(true);
    this.feedback.set('');
    if (!append) {
      this.rows.set([]);
      this.next.set(null);
    }
    try {
      const { data } = await this.client.read(listPersonalPrices({ ...this.client.options(), query: { ...this.filters, cursor } }));
      if (this.principal()?.workspaceId !== owner) return;
      this.rows.update(current => [...current, ...data.items]);
      this.next.set(data.nextCursor);
    } catch (error) {
      if (this.principal()?.workspaceId === owner) this.feedback.set(explainProblem(error));
    } finally { this.busy.set(false); }
  }

  protected format(row: PersonalFormatView): string {
    return historicFormat(row.netQuantity, row.netUnit, row.drainedQuantity, row.drainedUnit,
      row.packCount, row.perPieceQuantity, row.perPieceUnit);
  }

  protected location(row: PersonalPriceView): string {
    return [row.chain, row.storeAddress, row.storeCity].filter(Boolean).join(' · ') || row.printedMerchant || 'Punto vendita ignoto';
  }
}
