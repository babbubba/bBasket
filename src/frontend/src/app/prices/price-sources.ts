import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { distinctUntilChanged, map } from 'rxjs';
import { listPriceSources, reevaluatePriceSources } from '../api/generated/sdk.gen';
import type { PriceSourcesReevaluateInput, PriceSourcesSummaryView, PriceSourceView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { latestRequest, withTicket } from '../shared/latest-request';
import { day } from '../shared/dates';
import { receiptLink } from '../shared/receipt-link';
import {
  LinkAction, SourceAction, sourceAction, sourceReasonLabel, sourceStatusLabels, sourceStatusTones,
} from './price-text';
import { applyQuery, flagParam, idParam, oneOf, sameQuery } from './query-filters';
import { noun, plural } from '../shared/plural';

interface ActionRow { code: string; action: SourceAction }

const statuses = Object.keys(sourceStatusLabels);

/** Filtri applicati, letti dall'indirizzo (`stato`, `motivo`, `ricevuta`, `ritirate=si`). */
interface SourcesQuery {
  status?: string;
  reason?: string;
  receiptId?: string;
  withdrawn: boolean;
}

function readQuery(params: ParamMap): SourcesQuery {
  return {
    status: oneOf(params, 'stato', statuses), reason: idParam(params, 'motivo'), receiptId: idParam(params, 'ricevuta'),
    withdrawn: flagParam(params, 'ritirate'),
  };
}

/**
 * «Perché i miei prezzi non sono condivisi?»: stato e motivo reali delle fonti di prezzo del proprietario, con l'azione correttiva
 * suggerita dal server. L'interfaccia non attiva mai il consenso: porta alla pagina delle impostazioni.
 */
@Component({
  imports: [RouterLink, EmptyState, PageHeader, StatusBadge],
  providers: [ApiClient],
  templateUrl: './price-sources.html',
  styleUrl: './prices.css',
})
export class PriceSources {
  private readonly client = inject(ApiClient);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly requests = latestRequest();
  protected readonly applied = toSignal(this.route.queryParamMap.pipe(map(readQuery), distinctUntilChanged(sameQuery)),
    { requireSync: true });
  protected readonly sessionActive = computed(() => !!this.session.principal()?.workspaceId);
  protected readonly items = signal<PriceSourceView[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly summary = signal<PriceSourcesSummaryView | null>(null);
  protected readonly busy = signal(false);
  protected readonly loaded = signal(false);
  protected readonly reevaluating = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly statusLabels = sourceStatusLabels;
  protected readonly statusTones = sourceStatusTones;
  protected readonly reasonLabel = sourceReasonLabel;
  protected readonly plural = plural;
  protected readonly receiptLink = receiptLink;
  protected readonly day = day;
  protected readonly statuses = statuses;
  protected readonly counts = computed(() => (this.summary()?.byStatus ?? []).map(row => ({ ...row, count: Number(row.count) })));
  protected readonly reasons = computed(() => (this.summary()?.byReason ?? [])
    .map(row => ({ ...row, count: Number(row.count), action: sourceAction(row.suggestedAction, '') })));
  protected readonly filtered = computed(() => {
    const query = this.applied();
    return !!(query.status || query.reason || query.receiptId || query.withdrawn);
  });

  constructor() {
    effect(() => {
      const query = this.applied();
      const owner = this.session.principal()?.workspaceId;
      untracked(() => this.reload(query, owner));
    });
  }

  protected actions(source: PriceSourceView): ActionRow[] {
    const codes = [...new Set(source.suggestedActions.length ? source.suggestedActions : [source.suggestedAction])];
    return codes.flatMap(code => {
      const action = code === 'None' ? null : sourceAction(code, source.receiptId);
      return action ? [{ code, action }] : [];
    });
  }

  protected link(action: SourceAction): LinkAction | null {
    return action.kind === 'link' ? action : null;
  }

  /** Il motivo appartiene a uno stato: cambiando stato il filtro per motivo decade. */
  protected async setStatus(value: string): Promise<void> {
    await this.navigate({ stato: value || null, motivo: null });
  }

  protected async showReason(status: string, reason: string): Promise<void> {
    await this.navigate({ stato: status || null, motivo: reason || null });
  }

  protected async clearFilters(): Promise<void> {
    await this.navigate({ stato: null, motivo: null, ricevuta: null, ritirate: null });
  }

  protected async toggleWithdrawn(value: boolean): Promise<void> {
    await this.navigate({ ritirate: value ? 'si' : null });
  }

  protected async more(): Promise<void> {
    const cursor = this.next();
    // Il pulsante è disattivato durante un caricamento: il cursore in mano sarebbe di una pagina che sta per essere sostituita.
    if (!cursor || this.busy()) return;
    await this.fetch(this.applied(), cursor);
  }

  protected retry(): void {
    this.reload(this.applied(), this.session.principal()?.workspaceId);
  }

  /** Rivaluta le fonti (tutte o di una ricevuta): non concede mai il consenso e non crea duplicati. */
  protected async reevaluate(receiptId?: string): Promise<void> {
    if (this.reevaluating()) return;
    this.reevaluating.set(true);
    this.feedback.set('');
    this.notice.set('');
    try {
      const body: PriceSourcesReevaluateInput = { receiptIds: receiptId ? [receiptId] : null };
      const { data } = await this.client.mutate(['reevaluate', receiptId ?? 'all'], undefined,
        headers => reevaluatePriceSources({ ...this.client.options(), headers, body }));
      const checked = `${noun(data.evaluated, 'Controllata', 'Controllate')} ${plural(data.evaluated, 'fonte', 'fonti')}`;
      this.notice.set(Number(data.changed) > 0
        ? `${checked}: ${data.changed} ${noun(data.changed, 'aggiornata', 'aggiornate')}.`
        : `${checked}: nessuna è cambiata.`);
    } catch (error) {
      this.feedback.set(explainProblem(error));
      return;
    } finally {
      this.reevaluating.set(false);
    }
    // Ricarica con i filtri correnti: annulla l'eventuale caricamento partito durante la rivalutazione.
    this.retry();
  }

  private navigate(params: Record<string, string | null>): Promise<void> {
    return applyQuery(this.router, this.route, params, readQuery, () => this.retry());
  }

  private reload(query: SourcesQuery, owner: string | null | undefined): void {
    this.items.set([]);
    this.next.set(null);
    this.loaded.set(false);
    if (!owner) {
      this.summary.set(null);
      this.requests.cancel();
      this.busy.set(false);
      return;
    }
    void this.fetch(query);
  }

  private async fetch(query: SourcesQuery, cursor?: string): Promise<void> {
    const ticket = this.requests.begin();
    this.busy.set(true);
    this.feedback.set('');
    try {
      const { data } = await this.client.read(listPriceSources({ ...withTicket(this.client.options(), ticket), query: {
        status: query.status, reason: query.reason, receiptId: query.receiptId,
        current: query.withdrawn || query.status === 'Withdrawn' ? undefined : true, limit: 25, cursor,
      } }));
      if (!ticket.current()) return;
      this.items.update(rows => cursor ? [...rows, ...data.items] : data.items);
      this.next.set(data.nextCursor);
      // Il riepilogo arriva solo con la prima pagina (`null` nelle successive): quello della prima resta valido.
      if (!cursor) this.summary.set(data.summary);
      this.loaded.set(true);
    } catch (error) {
      if (ticket.current()) this.feedback.set(explainProblem(error));
    } finally {
      if (ticket.current()) this.busy.set(false);
    }
  }
}
