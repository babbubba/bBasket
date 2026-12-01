import { DatePipe } from '@angular/common';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { Session } from '../auth/session';
import { decideContributionAuthorization, listContributionAuthorizations } from '../api/generated/sdk.gen';
import type { ContributionView } from '../api/generated/types.gen';
import { ReceiptClient } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';

interface Setting { type: 'Catalog' | 'Alias' | 'Nutrition'; title: string; on: string; off: string; }

const settings: Setting[] = [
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

@Component({
  selector: 'basket-settings',
  imports: [DatePipe, IonButton, RouterLink],
  providers: [ReceiptClient],
  templateUrl: './settings.html',
  styleUrls: ['../receipts/receipts.css', '../catalog/catalog.css'],
})
export class Settings {
  private readonly session = inject(Session);
  private readonly client = inject(ReceiptClient);
  protected readonly settings = settings;
  protected readonly number = Number;
  protected readonly rows = signal<ContributionView[]>([]);
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly confirming = signal<string | null>(null);

  constructor() {
    effect(() => {
      if (this.session.principal()) untracked(() => void this.load());
    });
  }

  protected state(type: string): ContributionView | undefined {
    return this.rows().find(row => row.type === type);
  }

  protected async load(): Promise<void> {
    await this.run(async () => {
      this.rows.set((await this.client.read(listContributionAuthorizations(this.client.options()))).data);
    });
  }

  protected async decide(type: string, authorized: boolean): Promise<void> {
    const current = this.state(type);
    await this.run(async () => {
      const { data } = await this.client.mutate(['contribution', type, authorized, current?.version ?? 0], undefined,
        headers => decideContributionAuthorization({ ...this.client.options(), headers, path: { type },
          body: { authorized, reason: null, expectedVersion: current && Number(current.version) > 0 ? current.version : null } }));
      this.rows.update(rows => [...rows.filter(row => row.type !== type), data]);
      this.confirming.set(null);
      this.notice.set(authorized ? 'Condivisione autorizzata.'
        : 'Condivisione revocata: i contributi già approvati non sono più pubblicabili finché un curatore non li riesamina.');
    });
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
