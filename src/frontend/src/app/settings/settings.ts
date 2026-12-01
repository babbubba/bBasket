import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { StatusBadge } from '../shared/ui/status-badge';
import { Session } from '../auth/session';
import { decideContributionAuthorization, listContributionAuthorizations, listPriceSources } from '../api/generated/sdk.gen';
import type { ContributionView, PriceSourceView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';

interface Setting { type: 'Price' | 'Catalog' | 'Alias' | 'Nutrition'; title: string; on: string; off: string; }

const settings: Setting[] = [
  { type: 'Price', title: 'Prezzi osservati',
    on: 'I prezzi idonei degli acquisti confermati vengono condivisi automaticamente, anche per gli acquisti già registrati.',
    off: 'I tuoi prezzi non vengono condivisi. Puoi attivare la condivisione automatica dei prezzi idonei con un’unica autorizzazione.' },
  { type: 'Catalog', title: 'Proposte di catalogo',
    on: 'Puoi inviare ai curatori le proposte di prodotti, marche e formati.',
    off: 'Le tue proposte restano private e non possono essere inviate.' },
  { type: 'Alias', title: 'Alias degli scontrini',
    on: 'Puoi proporre che un testo stampato sullo scontrino identifichi un prodotto per tutti.',
    off: 'Gli alias restano privati e non possono essere condivisi.' },
  { type: 'Nutrition', title: 'Valori nutrizionali',
    on: 'Puoi inviare ai curatori le tabelle nutrizionali che inserisci tu. Le foto delle etichette restano private.',
    off: 'Le tue tabelle nutrizionali restano private e non possono essere inviate.' },
];

const sourceStatuses: Record<string, string> = {
  Published: 'Pubblicato', PendingIdentity: 'Identità da verificare', PendingAuthorization: 'Autorizzazione necessaria',
  PendingReview: 'Dati da verificare', Ineligible: 'Non idoneo', Withdrawn: 'Ritirato',
};

@Component({
  selector: 'basket-settings',
  imports: [DatePipe, EmptyState, PageHeader, StatusBadge, RouterLink],
  providers: [ReceiptClient],
  templateUrl: './settings.html',
  styleUrls: ['../catalog/catalog-ui.css', './settings.css'],
})
export class Settings {
  private readonly session = inject(Session);
  private readonly client = inject(ReceiptClient);
  protected readonly hasWorkspace = computed(() => !!this.session.principal()?.workspaceId);
  protected readonly settings = settings;
  protected readonly number = Number;
  protected readonly rows = signal<ContributionView[]>([]);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly confirming = signal<string | null>(null);
  protected readonly priceSources = signal<PriceSourceView[]>([]);
  protected readonly priceSourcesOpen = signal(false);
  protected readonly priceSourcesBusy = signal(false);
  protected readonly priceSourcesFeedback = signal('');
  protected readonly priceSourcesNext = signal<string | null>(null);
  protected readonly sourceStatuses = sourceStatuses;

  constructor() {
    effect(() => {
      const owner = this.session.principal()?.workspaceId;
      untracked(() => {
        this.rows.set([]);
        this.priceSources.set([]);
        this.priceSourcesOpen.set(false);
        this.priceSourcesNext.set(null);
        if (owner) void this.load();
      });
    });
  }

  protected state(type: string): ContributionView | undefined {
    return this.rows().find(row => row.type === type);
  }

  protected async load(): Promise<void> {
    const owner = this.session.principal()?.workspaceId;
    if (!owner) return;
    await this.run(async () => {
      const { data } = await this.client.read(listContributionAuthorizations(this.client.options()));
      if (this.session.principal()?.workspaceId === owner) this.rows.set(data);
    });
  }

  protected async decide(type: string, authorized: boolean): Promise<void> {
    const current = this.state(type);
    const owner = this.session.principal()?.workspaceId;
    if (!owner) return;
    await this.run(async () => {
      const { data } = await this.client.mutate(['contribution', type, authorized, current?.version ?? 0], undefined,
        headers => decideContributionAuthorization({ ...this.client.options(), headers, path: { type },
          body: { authorized, reason: null, expectedVersion: current && Number(current.version) > 0 ? current.version : null } }));
      if (this.session.principal()?.workspaceId !== owner) return;
      this.rows.update(rows => [...rows.filter(row => row.type !== type), data]);
      this.confirming.set(null);
      this.notice.set(authorized ? 'Condivisione autorizzata.' : type === 'Price'
        ? 'Condivisione revocata. Le tue osservazioni di prezzo sono state ritirate dal mercato.'
        : 'Condivisione revocata. Le proposte già approvate richiedono un riesame del curatore.');
      if (type === 'Price' && this.priceSourcesOpen()) await this.loadPriceSources();
    });
  }

  protected async loadPriceSources(append = false): Promise<void> {
    const owner = this.session.principal()?.workspaceId;
    if (!owner || this.priceSourcesBusy()) return;
    this.priceSourcesOpen.set(true);
    this.priceSourcesBusy.set(true);
    this.priceSourcesFeedback.set('');
    try {
      const cursor = append ? this.priceSourcesNext() ?? undefined : undefined;
      const { data } = await this.client.read(listPriceSources({ ...this.client.options(), query: { cursor, limit: 20 } }));
      if (!this.priceSourcesOpen() || this.session.principal()?.workspaceId !== owner) return;
      this.priceSources.update(rows => append ? [...rows, ...data.items] : data.items);
      this.priceSourcesNext.set(data.nextCursor);
    } catch (error) {
      if (this.session.principal()?.workspaceId === owner) this.priceSourcesFeedback.set(explainProblem(error));
    } finally { this.priceSourcesBusy.set(false); }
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
