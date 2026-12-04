import { afterNextRender, Component, computed, effect, ElementRef, inject, Injector, input, output, signal, untracked, viewChild, WritableSignal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { IonButton } from '@ionic/angular';
import { createProposalBundle, submitProposalBundle } from '../api/generated/sdk.gen';
import type { ProposalItemInput, RetailerPrefillView } from '../api/generated/types.gen';
import { ApiClient } from '../shared/api-client';
import { explainProblem, type ProblemContext } from '../shared/problems';
import { retailerFieldRules } from '../shared/store-text';

export interface ProposalSent { bundleId: string; submitted: boolean; }
interface Created { id: string; version: number | string; }

const authorizationMessage = 'Per creare e inviare proposte serve l’autorizzazione al contributo «Catalogo». Concedila in Impostazioni › Condivisione contributi, poi riprova.';
/** Qui un 403 significa sempre «manca l'autorizzazione al contributo», qualunque sia il codice. */
const proposalContext: ProblemContext = {
  codes: { authorization_required: authorizationMessage, forbidden: authorizationMessage },
  statuses: { 403: authorizationMessage },
};
const explainProposal = (error: unknown) => explainProblem(error, proposalContext);

/**
 * Proposta di un nuovo punto vendita (e, se mancano, della sua insegna e della società), precompilata con ciò che è stampato
 * sullo scontrino. Un campo non stampato resta vuoto: nulla viene inventato, salvo il paese, che parte da «IT» ed è modificabile.
 * I campi si precompilano solo per un nuovo scontrino o finché l'utente non li ha toccati: una rilettura non cancella ciò che ha scritto.
 */
@Component({
  selector: 'bb-store-proposal',
  imports: [IonButton, RouterLink],
  templateUrl: './store-proposal.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class StoreProposal {
  private readonly client = inject(ApiClient);
  private readonly injector = inject(Injector);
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
  /** Bozza creata ma non inviata: «Riprova invio» la invia con la stessa versione. */
  protected readonly unsent = signal<Created | null>(null);
  private readonly touched = signal(false);
  private filledFor: string | null = null;
  private readonly outcome = viewChild<ElementRef<HTMLElement>>('outcome');
  protected readonly chain = computed(() => this.prefill().chain);
  protected readonly legal = computed(() => this.prefill().legalEntity);
  protected readonly rules = computed(() => retailerFieldRules(this.country()));
  protected readonly valid = computed(() => (!!this.chain() || !!this.chainName().trim())
    && (!!this.storeCode().trim() || !!this.address().trim()) && /^[A-Za-z]{2}$/.test(this.country().trim()));

  constructor() {
    effect(() => {
      const data = this.prefill();
      untracked(() => {
        const sameReceipt = this.filledFor === data.receiptId;
        if (sameReceipt && (this.touched() || this.result() || this.busy())) return;
        this.filledFor = data.receiptId;
        this.fill(data);
        if (!sameReceipt) {
          // Nuovo scontrino: i campi appena precompilati non sono stati toccati, la rilettura successiva può aggiornarli.
          this.touched.set(false);
          this.result.set(null);
          this.unsent.set(null);
          this.error.set('');
        }
      });
    });
  }

  private fill(data: RetailerPrefillView): void {
    const printed = data.printed;
    this.chainName.set(printed.name ?? '');
    this.country.set(printed.country ?? 'IT');
    this.legalName.set(printed.legalName ?? '');
    this.vat.set(printed.vatNumber ?? '');
    this.storeCode.set(printed.storeCode ?? '');
    // Via e civico separati da CAP e città, che hanno campi propri; senza scomposizione resta la riga stampata.
    this.address.set(printed.street ?? printed.address ?? '');
    this.city.set(printed.city ?? '');
    this.postalCode.set(printed.postalCode ?? '');
  }

  protected edit(field: WritableSignal<string>, event: Event): void {
    field.set((event.target as HTMLInputElement).value);
    this.touched.set(true);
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
    try {
      // Stessa chiave di idempotenza finché il contenuto non cambia: un nuovo tentativo dopo un errore non duplica la proposta.
      const { data } = await this.client.mutate(['store-proposal', items], undefined,
        headers => createProposalBundle({ ...this.client.options(), headers, body: { items } }));
      if (submit) await this.submit({ id: data.id, version: data.version });
      else this.done({ bundleId: data.id, submitted: false });
    } catch (error) {
      this.error.set(explainProposal(error));
    } finally {
      this.busy.set(false);
    }
  }

  /** Nuovo tentativo di invio di una bozza già creata (la creazione non viene ripetuta). */
  protected async retrySubmit(): Promise<void> {
    const created = this.unsent();
    if (!created || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try { await this.submit(created); }
    finally { this.busy.set(false); }
  }

  private async submit(created: Created): Promise<void> {
    try {
      await this.client.mutate(['store-proposal-submit', created.id, created.version], undefined, headers => submitProposalBundle({
        ...this.client.options(), headers, path: { id: created.id }, body: { expectedVersion: created.version } }));
      this.unsent.set(null);
      this.done({ bundleId: created.id, submitted: true });
    } catch (error) {
      this.unsent.set(created);
      this.result.set({ bundleId: created.id, submitted: false });
      this.error.set(`La proposta è stata salvata in bozza ma non è stata inviata. ${explainProposal(error)}`);
      this.focusOutcome();
    }
  }

  private done(outcome: ProposalSent): void {
    this.result.set(outcome);
    this.sent.emit(outcome);
    this.focusOutcome();
  }

  private focusOutcome(): void {
    afterNextRender({ write: () => this.outcome()?.nativeElement.focus() }, { injector: this.injector });
  }
}
