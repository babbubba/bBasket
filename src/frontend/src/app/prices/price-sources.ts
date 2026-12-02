import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { listPriceSources, reevaluatePriceSources } from '../api/generated/sdk.gen';
import type { PriceSourcesReevaluateInput, PriceSourcesSummaryView, PriceSourceView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ReceiptClient } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { day } from './price-display';
import {
  explainPriceProblem, SourceAction, sourceAction, sourceReasonLabel, sourceStatusLabels, sourceStatusTones,
} from './price-text';

interface ActionRow { code: string; action: SourceAction }

/**
 * «Perché i miei prezzi non sono condivisi?»: stato e motivo reali delle fonti di prezzo del proprietario, con l'azione correttiva
 * suggerita dal server. L'interfaccia non attiva mai il consenso: porta alla pagina delle impostazioni.
 */
@Component({
  imports: [RouterLink, EmptyState, PageHeader, StatusBadge],
  providers: [ReceiptClient],
  templateUrl: './price-sources.html',
  styleUrl: './prices.css',
})
export class PriceSources {
  private readonly client = inject(ReceiptClient);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  protected readonly sessionActive = computed(() => !!this.session.principal()?.workspaceId);
  protected readonly items = signal<PriceSourceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly summary = signal<PriceSourcesSummaryView | null>(null);
  protected readonly status = signal('');
  protected readonly reason = signal('');
  protected readonly receiptId = signal(this.route.snapshot.queryParamMap.get('ricevuta') ?? '');
  protected readonly includeWithdrawn = signal(false);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly reevaluating = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly statusLabels = sourceStatusLabels;
  protected readonly statusTones = sourceStatusTones;
  protected readonly reasonLabel = sourceReasonLabel;
  protected readonly day = day;
  protected readonly statuses = Object.keys(sourceStatusLabels);
  protected readonly counts = computed(() => (this.summary()?.byStatus ?? []).map(row => ({ ...row, count: Number(row.count) })));
  protected readonly reasons = computed(() => (this.summary()?.byReason ?? [])
    .map(row => ({ ...row, count: Number(row.count), action: sourceAction(row.suggestedAction, '') })));
  protected readonly filtered = computed(() => !!(this.status() || this.reason() || this.receiptId() || this.includeWithdrawn()));

  constructor() {
    effect(() => {
      const owner = this.session.principal()?.workspaceId;
      untracked(() => {
        this.items.set([]);
        this.next.set(null);
        this.summary.set(null);
        this.loaded.set(false);
        if (owner) void this.load();
      });
    });
  }

  protected actions(source: PriceSourceView): ActionRow[] {
    const codes = [...new Set(source.suggestedActions.length ? source.suggestedActions : [source.suggestedAction])];
    return codes.flatMap(code => {
      const action = code === 'None' ? null : sourceAction(code, source.receiptId);
      return action ? [{ code, action }] : [];
    });
  }

  protected setStatus(value: string): void {
    this.status.set(value);
    void this.load();
  }

  protected showReason(status: string, reason: string): void {
    this.status.set(status);
    this.reason.set(reason);
    void this.load();
  }

  protected clearFilters(): void {
    this.status.set('');
    this.reason.set('');
    this.receiptId.set('');
    this.includeWithdrawn.set(false);
    void this.load();
  }

  protected toggleWithdrawn(value: boolean): void {
    this.includeWithdrawn.set(value);
    void this.load();
  }

  protected async load(append = false): Promise<void> {
    const owner = this.session.principal()?.workspaceId;
    if (!owner || this.busy()) return;
    const cursor = append ? this.next() ?? undefined : undefined;
    this.busy.set(true);
    this.feedback.set('');
    if (!append) {
      this.items.set([]);
      this.next.set(null);
    }
    try {
      const { data } = await this.client.read(listPriceSources({ ...this.client.options(), query: {
        status: this.status() || undefined, reason: this.reason() || undefined, receiptId: this.receiptId() || undefined,
        current: this.includeWithdrawn() || this.status() === 'Withdrawn' ? undefined : true, limit: 25, cursor,
      } }));
      if (this.session.principal()?.workspaceId !== owner) return;
      this.items.update(rows => append ? [...rows, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      this.summary.set(data.summary);
      this.loaded.set(true);
    } catch (error) {
      if (this.session.principal()?.workspaceId === owner) this.feedback.set(explainPriceProblem(error));
    } finally { this.busy.set(false); }
  }

  /** Rivaluta le fonti (tutte o di una ricevuta): non concede mai il consenso e non crea duplicati. */
  protected async reevaluate(receiptId?: string): Promise<void> {
    if (this.reevaluating() || this.busy()) return;
    this.reevaluating.set(true);
    this.feedback.set('');
    this.notice.set('');
    try {
      const body = (receiptId ? { receiptIds: [receiptId] } : {}) as PriceSourcesReevaluateInput;
      const { data } = await this.client.mutate(['reevaluate', receiptId ?? 'all'], undefined,
        headers => reevaluatePriceSources({ ...this.client.options(), headers, body }));
      this.notice.set(Number(data.changed) > 0
        ? `Controllate ${data.evaluated} fonti: ${data.changed} aggiornate.`
        : `Controllate ${data.evaluated} fonti: nessuna è cambiata.`);
    } catch (error) {
      this.feedback.set(explainPriceProblem(error));
      this.reevaluating.set(false);
      return;
    }
    this.reevaluating.set(false);
    await this.load();
  }
}
