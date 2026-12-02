import { Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { createProposalBundle, submitProposalBundle } from '../api/generated/sdk.gen';
import type { ProposalItemInput, RetailerPrefillView } from '../api/generated/types.gen';
import { explainProblem } from '../shared/problems';
import { ReceiptClient, RequestFailed } from './receipt-client';

export interface ProposalSent { bundleId: string; submitted: boolean; }

/**
 * Proposta di un nuovo punto vendita (e, se mancano, della sua insegna e della società), precompilata con ciò che è stampato
 * sullo scontrino. Un campo non stampato resta vuoto: nulla viene inventato, salvo il paese, che parte da «IT» ed è modificabile.
 */
@Component({
  selector: 'bb-store-proposal',
  imports: [IonButton, RouterLink],
  templateUrl: './store-proposal.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class StoreProposal {
  private readonly client = inject(ReceiptClient);
  readonly prefill = input.required<RetailerPrefillView>();
  readonly curator = input(false);
  readonly closed = output<void>();
  readonly sent = output<ProposalSent>();

  protected readonly chainName = signal('');
  protected readonly country = signal('IT');
  protected readonly legalName = signal('');
  protected readonly vat = signal('');
  protected readonly storeCode = signal('');
  protected readonly address = signal('');
  protected readonly city = signal('');
  protected readonly postalCode = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly result = signal<ProposalSent | null>(null);
  protected readonly chain = computed(() => this.prefill().chain);
  protected readonly legal = computed(() => this.prefill().legalEntity);
  protected readonly valid = computed(() => (!!this.chain() || !!this.chainName().trim())
    && (!!this.storeCode().trim() || !!this.address().trim()) && this.country().trim().length === 2);

  constructor() {
    effect(() => {
      const printed = this.prefill().printed;
      untracked(() => {
        this.chainName.set(printed.name ?? '');
        this.country.set(printed.country ?? 'IT');
        this.legalName.set(printed.legalName ?? '');
        this.vat.set(printed.vatNumber ?? '');
        this.storeCode.set(printed.storeCode ?? '');
        this.address.set(printed.address ?? '');
        this.city.set(printed.city ?? '');
        this.postalCode.set(printed.postalCode ?? '');
        this.result.set(null);
        this.error.set('');
      });
    });
  }

  private text(value: string): string | null { return value.trim() || null; }

  private items(): ProposalItemInput[] {
    const data = this.prefill();
    const evidence = { kind: 'Receipt', id: data.receiptId };
    const country = this.country().trim().toUpperCase();
    const items: ProposalItemInput[] = [];
    const chain = this.chain();
    if (!chain) items.push({ key: 'c', type: 'RetailChain', name: this.chainName().trim(), country, evidence });
    const legal = this.legal();
    const legalName = this.text(this.legalName());
    const newLegal = !legal && !!legalName;
    if (newLegal) items.push({ key: 'l', type: 'RetailerLegalEntity', name: legalName, country, vatNumber: this.text(this.vat()), evidence });
    items.push({
      key: 's', type: 'Store', storeCode: this.text(this.storeCode()), address: this.text(this.address()), city: this.text(this.city()),
      postalCode: this.text(this.postalCode()), country, evidence,
      ...(chain ? { chainId: chain.id } : { chainKey: 'c' }),
      ...(legal ? { legalEntityId: legal.id } : newLegal ? { legalEntityKey: 'l' } : {}),
    });
    return items;
  }

  protected async send(submit: boolean): Promise<void> {
    if (!this.valid() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const items = this.items();
    let bundleId: string | null = null;
    try {
      // Stessa chiave di idempotenza finché il contenuto non cambia: un nuovo tentativo dopo un errore non duplica la proposta.
      const { data } = await this.client.mutate(['store-proposal', items], undefined,
        headers => createProposalBundle({ ...this.client.options(), headers, body: { items } }));
      bundleId = data.id;
      if (submit) {
        await this.client.mutate(['store-proposal-submit', data.id, data.version], undefined, headers => submitProposalBundle({
          ...this.client.options(), headers, path: { id: data.id }, body: { expectedVersion: data.version } }));
      }
      const outcome = { bundleId, submitted: submit };
      this.result.set(outcome);
      this.sent.emit(outcome);
    } catch (error) {
      if (bundleId) {
        this.result.set({ bundleId, submitted: false });
        this.error.set(`La proposta è stata salvata in bozza ma non è stata inviata. ${explainProblem(error)}`);
      } else if (error instanceof RequestFailed && error.status === 403) {
        this.error.set('Per creare e inviare proposte serve l’autorizzazione al contributo «Catalogo». Concedila in Impostazioni › Condivisione contributi, poi riprova.');
      } else {
        this.error.set(explainProblem(error));
      }
    } finally {
      this.busy.set(false);
    }
  }
}
