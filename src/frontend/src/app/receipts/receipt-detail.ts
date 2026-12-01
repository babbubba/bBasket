import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, input, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { IonButton, IonProgressBar } from '@ionic/angular';
import { cancelReceiptDraft, confirmReceiptDraft, createProposalFromLine, decideReceiptDuplicate, editReceiptDraft, getApiV1ReceiptsById,
  listReceiptRevisions, readReceiptDraft, readReceiptExtraction, readReceiptJob, readReceiptRevision,
  reprocessReceipt, reviseReceipt, reviewReceiptDraft, voidReceipt } from '../api/generated/sdk.gen';
import type { DuplicateDecisionInput, ExtractionView, ReceiptAnomaly, ReceiptConfirmationInput, ReceiptDraftView, ReceiptHeaderInput,
  ReceiptHistoryResponse, ReceiptJobView, ReceiptLineInput, ReceiptLineView, ReceiptReviewResponse, ReceiptRevisionView,
  ReceiptStatusResponse } from '../api/generated/types.gen';
import { explain, ReceiptClient, RequestFailed } from './receipt-client';
import { explainProblem } from '../shared/problems';
import { LineEvidence, ReceiptEvidence } from './receipt-evidence';
import { AcceptEvent, ProposeEvent, ReceiptResolution } from './receipt-resolution';

interface Versioned<T> { data: T; etag: string; }
interface EditorLine extends ReceiptLineInput { key: string; source?: ReceiptLineView; }
type Action = 'revision' | 'reprocess' | 'cancel' | 'void';
type Tab = 'draft' | 'published' | 'history';

const kinds = [ ['Product', 'Prodotto'], ['Service', 'Servizio'], ['Deposit', 'Deposito'],
  ['Return', 'Reso'], ['Unknown', 'Da classificare'] ];
const editableStatuses = new Set(['Draft', 'NeedsReview', 'Failed']);
const terminalJobs = new Set(['Succeeded', 'Failed', 'Cancelled']);
const labels: Record<string, string> = {
  MissingDate: 'Inserisci la data dello scontrino.', MissingCurrency: 'Inserisci la valuta.',
  UnsupportedCurrency: 'Valuta non supportata.', MissingTotal: 'Inserisci il totale stampato.',
  DuplicateCandidate: 'Verifica il possibile duplicato.', IncompleteCoverage: 'Copertura delle voci da verificare.',
  MissingEconomicComponent: 'Manca un importo da contabilizzare.', MissingLineAmount: 'Manca l’importo di una riga.',
  UnknownEconomicKind: 'Verifica le voci da classificare.', UnknownInclusion: 'Non è chiaro se la voce sia inclusa nel totale.',
  InvalidComponent: 'Componente economica non valida.', DuplicateCanonicalEvent: 'Una voce economica ricorre più volte.',
  DuplicateEconomicSource: 'La stessa fonte è conteggiata più volte.', InvalidEconomicEvidence: 'Riferimento a una fonte non valido.',
  InvalidSourceAllocation: 'Attribuzione della fonte non valida.', InvalidIncludedParent: 'Voce inclusa senza un riferimento valido.',
  InvalidLineReference: 'Riferimento alla riga non valido.', InvalidQuantity: 'Quantità non valida.', InvalidAmount: 'Importo non valido.',
  AmountOutOfRange: 'Importo fuori intervallo.', QuantityPriceMismatch: 'Quantità e prezzo unitario non quadrano.',
  LineAmountMismatch: 'L’importo della riga non quadra.', TotalMismatch: 'Il totale calcolato differisce dal totale stampato.',
  IncompletePayments: 'Pagamenti incompleti: la quadratura dei pagamenti non è verificabile.', PaymentMismatch: 'I pagamenti differiscono dal totale.',
  ExistingDraftValuesPreserved: 'I valori già presenti sono stati preservati.', InvalidBoundingBox: 'Alcune posizioni sulla foto sono imprecise.',
  UnknownEconomicClaim: 'Alcune voci estratte richiedono una verifica.', UnverifiedPaymentAmount: 'Alcuni importi dei pagamenti sono da verificare.',
  ManualReviewRequired: 'Completa la bozza confrontandola con l’originale.',
  WidenedReference: 'Alcuni articoli su più righe sono stati ricomposti con l’importo stampato sulla riga adiacente.',
  AmountFromCitedFragment: 'Per alcune voci è stato usato l’unico importo stampato sulla riga indicata: verifica gli importi.',
  DroppedReference: 'Alcuni riferimenti proposti non erano verificabili sul testo stampato e sono stati ignorati.',
  BudgetExceeded: 'Una parte dello scontrino non è stata letta: limite di chiamate raggiunto.',
  LineAmountMissing: 'Una o più righe hanno l’importo illeggibile o mancante: completa l’importo dalla foto.',
  CashAppliedPaymentIgnored: 'Il contante è stato calcolato come consegnato meno resto.',
  RepeatedPaymentAmount: 'Due pagamenti hanno lo stesso importo: controlla che il dettaglio dei pagamenti non sia contato due volte.',
  TenderReadAsPayment: 'Un importo letto come contante consegnato è stato registrato come il pagamento indicato sulla sua riga (buono o elettronico).',
  PaymentSummaryNotCounted: 'La riga «importo pagato» ripete un pagamento già registrato e non è stata contata.',
  PaymentMethodFromLabel: 'Il tipo di pagamento è stato preso dall’etichetta stampata sulla sua riga.',
  PaymentDetailNotCounted: 'Il dettaglio delle forme di pagamento ripete pagamenti già registrati e non è stato contato di nuovo.',
  AnnotationUnlinked: 'Un’annotazione stampata non è stata associata a nessuna riga.',
  AnnotationOverlapsEvent: 'Un’annotazione coincide con una riga già registrata.',
  'MissingFact:Total': 'Il totale non è stato letto dalla foto: inseriscilo a mano.',
  'MissingFact:Date': 'La data non è stata letta dalla foto: inseriscila a mano.',
  'MissingFact:Merchant': 'L’esercente non è stato letto dalla foto.',
};
const paymentKinds: Record<string, string> = {
  Cash: 'Contanti', Card: 'Carta o pagamento elettronico', Voucher: 'Buono pasto', Other: 'Altro pagamento', Unknown: 'Pagamento',
};
const anomalyKinds: Record<string, string> = {
  Item: 'Prodotto', Service: 'Servizio', Deposit: 'Deposito', Return: 'Reso', Discount: 'Sconto', Rounding: 'Arrotondamento',
  AppliedPayment: 'Pagamento', Tendered: 'Contanti consegnati', Change: 'Resto', Unknown: 'Voce', Total: 'Totale',
  Date: 'Data', Time: 'Ora', Number: 'Numero documento', Currency: 'Valuta', Merchant: 'Esercente', Address: 'Indirizzo',
  Quantity: 'quantità', UnitPrice: 'prezzo unitario', VatRate: 'aliquota', LegalName: 'Ragione sociale', VatNumber: 'Partita IVA',
  Note: 'Annotazione',
};
const anomalyReasons: Record<string, string> = {
  InvalidFragmentReference: 'riferimento alla riga stampata non valido', UnknownToken: 'valore non presente sullo scontrino',
  TokenOutsideCitedFragments: 'valore stampato in un’altra riga', TokenFormNotAllowed: 'valore di tipo non atteso',
  TokenAlreadyUsed: 'valore già usato da un’altra voce', MissingToken: 'valore mancante', InvalidPrintedValue: 'valore stampato non valido',
  DuplicateFact: 'dato indicato più volte', DuplicateEvent: 'voce indicata più volte', UnsupportedEventKind: 'tipo di voce non supportato',
  UncoveredPrintedAmount: 'importo non associato a nessuna voce', CallBudgetExhausted: 'limite di chiamate raggiunto',
  AmountOnAnnotationRow: 'importo stampato su una riga di annotazione, forse spostato dalla riga di un articolo',
  UnusedAmountInCitedRows: 'importo stampato nelle righe dell’articolo ma non usato',
  DiscountAmountNotNegative: 'sconto con importo non negativo',
  UnreadAmountInPrintedRow: 'riga di tabella senza importo leggibile',
};

function editableLine(row: ReceiptLineView): EditorLine {
  const { lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount } = row;
  return { key: lineIdentityId, lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount, source: row };
}

function decimal(value: string | null): string | null {
  return value?.trim().replace(',', '.') || null;
}

@Component({
  selector: 'receipt-detail',
  imports: [DatePipe, FormsModule, IonButton, IonProgressBar, NgTemplateOutlet, ReceiptEvidence, ReceiptResolution, RouterLink],
  providers: [ReceiptClient],
  templateUrl: './receipt-detail.html',
  styleUrl: './receipts.css',
})
export class ReceiptDetail implements OnInit {
  private readonly client = inject(ReceiptClient);
  private readonly destroy = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private timer?: number;
  private jobId: string | null = null;
  readonly receiptId = input.required<string>();
  readonly initialJobId = input<string | null>(null);
  protected readonly document = signal<Versioned<ReceiptStatusResponse> | null>(null);
  protected readonly draft = signal<Versioned<ReceiptDraftView> | null>(null);
  protected readonly review = signal<ReceiptReviewResponse | null>(null);
  protected readonly extraction = signal<ExtractionView | null>(null);
  protected readonly previous = signal<ReceiptDraftView | null>(null);
  protected readonly job = signal<ReceiptJobView | null>(null);
  protected readonly publication = signal<ReceiptRevisionView | null>(null);
  protected readonly history = signal<ReceiptHistoryResponse | null>(null);
  protected readonly header = signal<ReceiptHeaderInput | null>(null);
  protected readonly lines = signal<EditorLine[]>([]);
  protected readonly tab = signal<Tab>('draft');
  protected readonly busy = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly proposalCreated = signal(false);
  protected readonly needsReload = signal(false);
  protected readonly selection = signal<{ id: string } | null>(null);
  protected readonly ratio = signal(42);
  protected readonly attested = signal(false);
  protected readonly discrepancyReason = signal('');
  protected readonly candidate = signal('');
  protected readonly duplicateDecision = signal('KeepBoth');
  protected readonly duplicateReason = signal('');
  protected readonly action = signal<Action | null>(null);
  protected readonly actionReason = signal('');
  protected readonly kinds = kinds;
  protected readonly editable = computed(() => editableStatuses.has(this.draft()?.data.status ?? ''));
  protected readonly itemPublished = computed(() => this.document()?.data.publishedRevisionId != null);
  protected readonly dirty = computed(() => {
    const base = this.draft()?.data;
    return !!base && (JSON.stringify(this.header()) !== JSON.stringify(base.header) || this.linesChanged());
  });
  protected readonly lineSources = computed<LineEvidence[]>(() => this.extraction()?.review.lineSources ?? []);
  protected readonly resolution = computed(() => this.extraction()?.review.resolution ?? null);
  protected readonly resolutionLocked = computed(() => !this.editable() || this.dirty() || this.busy() || this.needsReload());
  protected readonly anomalies = computed<ReceiptAnomaly[]>(() => this.extraction()?.review.anomalies ?? []);
  protected readonly legalName = computed(() => this.extraction()?.review.merchantLegalName ?? null);
  // Annotation rows (promotion labels, offer text) printed under an article, by line identity, in print order.
  protected readonly annotations = computed(() => {
    const view = this.extraction();
    const result = new Map<string, string[]>();
    if (!view?.review.lineAnnotations?.length) return result;
    const printed = new Map(view.fragments.map(fragment => [fragment.id, fragment]));
    for (const row of view.review.lineAnnotations) {
      const texts = row.fragmentIds.flatMap(id => printed.get(id) ?? []).sort((a, b) => Number(a.sequence) - Number(b.sequence))
        .map(fragment => fragment.rawText);
      if (texts.length) result.set(row.lineIdentityId, texts);
    }
    return result;
  });
  protected readonly flagged = computed(() => this.lines().filter(line => this.isFlagged(line)));
  protected readonly regular = computed(() => this.lines().filter(line => !this.isFlagged(line)));
  protected readonly canConfirm = computed(() => {
    const review = this.review();
    if (!review || !this.editable() || this.dirty() || this.needsReload() || this.draft()?.data.duplicate?.pending) return false;
    return review.canConfirmNormally || (this.attested() && review.computedDue !== null
      && review.issues.every(issue => issue.code === 'IncompleteCoverage' || issue.severity === 'Warning'));
  });
  protected readonly canDiscrepancy = computed(() => {
    const review = this.review();
    return !!review?.canConfirmWithException && review.mayConfirmDiscrepancy && !this.canConfirm() && !this.dirty()
      && !this.needsReload() && !this.draft()?.data.duplicate?.pending
      && review.issues.some(issue => issue.code !== 'IncompleteCoverage' && issue.severity === 'Review');
  });

  constructor() { this.destroy.onDestroy(() => window.clearTimeout(this.timer)); }

  ngOnInit(): void {
    this.jobId = this.initialJobId();
    void this.reload();
  }

  protected label(value: string): string { return labels[value] ?? value; }

  protected paymentKind(kind: string): string { return paymentKinds[kind] ?? kind; }

  protected anomalyTitle(anomaly: ReceiptAnomaly): string {
    const [kind = '', field] = anomaly.eventKind.split('.');
    const subject = `${anomalyKinds[kind] ?? kind}${field ? ` · ${anomalyKinds[field] ?? field}` : ''}`;
    switch (anomaly.code) {
      case 'DroppedEvent': return `Riga non registrata: ${subject}`;
      case 'DroppedField': return `Dato non registrato: ${subject}`;
      case 'UncoveredAmount': return 'Importo stampato non associato a una voce';
      case 'UnreadAmount': return `Importo illeggibile: ${subject}`;
      case 'UncitedRow': return 'Riga stampata non registrata';
      case 'BudgetExhaustedSegment':
        return `Parte non letta: pagina ${Number(anomaly.pageIndex) + 1}, sezione ${Number(anomaly.segmentIndex) + 1}`;
      default: return anomaly.code;
    }
  }

  protected anomalyDetail(anomaly: ReceiptAnomaly): string {
    const reason = anomalyReasons[anomaly.reason] ?? anomaly.reason;
    return anomaly.amountText ? `Importo stampato ${anomaly.amountText} · ${reason}` : reason;
  }

  protected amount(value: string | null | undefined, currency?: string | null): string {
    return value == null ? '—' : `${value.replace('.', ',')} ${currency === 'EUR' ? '€' : currency ?? ''}`.trim();
  }

  protected async reload(): Promise<void> {
    await this.run(async () => this.load());
  }

  private async load(preferred?: Tab): Promise<void> {
    window.clearTimeout(this.timer);
    const receiptId = this.receiptId();
    this.document.set(await this.client.read(getApiV1ReceiptsById({ ...this.client.options(), path: { id: receiptId } })));
    const document = this.document()!.data;
    this.resetControls();
    this.draft.set(null);
    this.review.set(null);
    this.extraction.set(null);
    this.previous.set(null);
    this.publication.set(null);
    this.history.set(null);
    if (document.workingDraftId) {
      await this.loadDraft(document.workingDraftId);
    } else {
      this.header.set(null);
      this.lines.set([]);
    }
    if (document.publishedRevisionId) {
      await this.readPublished(document.publishedRevisionId);
    }
    this.tab.set(preferred ?? (document.workingDraftId ? 'draft' : 'published'));
    this.needsReload.set(false);
    if (this.draft()?.data.status === 'Processing') this.schedulePoll();
  }

  private async loadDraft(draftId: string): Promise<void> {
    const receiptId = this.receiptId();
    const path = { receiptId, draftId };
    const view = await this.client.read(readReceiptDraft({ ...this.client.options(), path }));
    this.draft.set(view);
    this.header.set(view.data.header);
    this.lines.set(view.data.lines.map(editableLine));
    this.candidate.set(view.data.duplicate?.candidateReceiptIds[0] ?? '');
    const result = await this.client.read(reviewReceiptDraft({ ...this.client.options(), path }));
    if (result.etag !== view.etag && view.data.status !== 'Processing') throw new RequestFailed(412);
    this.review.set(result.data);
    if (view.data.images.length && view.data.status !== 'Processing') {
      const extraction = await this.optional(this.client.read(readReceiptExtraction({ ...this.client.options(), path })));
      this.extraction.set(extraction?.data ?? null);
      if (extraction) this.jobId = extraction.data.jobId;
    }
    if (view.data.previousWorkingDraftId) {
      const previous = await this.optional(this.client.read(readReceiptDraft({ ...this.client.options(),
        path: { receiptId, draftId: view.data.previousWorkingDraftId } })));
      this.previous.set(previous?.data ?? null);
    }
  }

  protected async show(tab: Tab): Promise<void> {
    if (tab === 'history' && !this.history()) { await this.loadHistory(); return; }
    this.tab.set(tab);
  }

  protected async loadHistory(append = false): Promise<void> {
    await this.run(async () => {
      const before = append ? this.history()?.nextBefore ?? undefined : undefined;
      const { data } = await this.client.read(listReceiptRevisions({ ...this.client.options(),
        path: { receiptId: this.receiptId() }, query: { limit: 20, before } }));
      this.history.update(history => append && history ? { ...data, items: [...history.items, ...data.items] } : data);
      this.tab.set('history');
    });
  }

  protected async openRevision(id: string): Promise<void> {
    await this.run(async () => { await this.readPublished(id); this.tab.set('published'); });
  }

  private async readPublished(revisionId: string): Promise<void> {
    const { data } = await this.client.read(readReceiptRevision({ ...this.client.options(), path: { receiptId: this.receiptId(), revisionId } }));
    this.publication.set(data);
  }

  protected setHeader<K extends keyof ReceiptHeaderInput>(key: K, value: ReceiptHeaderInput[K]): void {
    this.header.update(header => header ? { ...header, [key]: value || null } : null);
  }

  protected setLine<K extends keyof ReceiptLineInput>(key: string, field: K, value: ReceiptLineInput[K]): void {
    this.lines.update(lines => lines.map(line => line.key === key ? { ...line, [field]: value || null } : line));
  }

  protected addLine(): void {
    const key = crypto.randomUUID();
    this.lines.update(lines => [...lines, { key, lineIdentityId: null, description: null, kind: 'Product',
      quantity: null, saleUnit: null, unitPrice: null, lineAmount: null }]);
    this.chooseLine(key, true);
  }

  protected removeLine(key: string): void {
    this.lines.update(lines => lines.filter(line => line.key !== key));
    if (this.selection()?.id === key) this.selection.set(null);
  }

  protected chooseLine(key: string, reveal = false): void {
    if (this.selection()?.id !== key) this.selection.set({ id: key });
    if (!reveal) return;
    window.requestAnimationFrame(() => {
      const row = this.host.nativeElement.querySelector<HTMLElement>(`[id="line-${key}"]`);
      if (!row) return;
      const group = row.closest('details');
      if (group) group.open = true;
      row.focus({ preventScroll: true });
      row.scrollIntoView({ block: 'nearest' });
    });
  }

  protected isFlagged(line: EditorLine): boolean {
    const source = line.source;
    return !source || source.kind === 'Unknown' || !source.lineAmount || !(source.description || source.rawText)
      || !!this.review()?.issues.some(issue => issue.entityId === source.lineVersionId);
  }

  protected async save(): Promise<void> {
    const draft = this.draft();
    const header = this.header();
    if (!draft || !header || !this.dirty()) return;
    await this.run(async () => {
      const body = {
        header: JSON.stringify(header) === JSON.stringify(draft.data.header) ? null : { ...header, declaredTotal: decimal(header.declaredTotal) },
        lines: this.linesChanged() ? this.lines().map(({ lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount }) =>
          ({ lineIdentityId, description, kind, quantity: decimal(quantity), saleUnit, unitPrice: decimal(unitPrice), lineAmount: decimal(lineAmount) })) : null,
      };
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      const result = await this.client.mutate(undefined, draft.etag,
        headers => editReceiptDraft({ ...this.client.options(), headers, path, body }));
      this.draft.set(result);
      this.header.set(result.data.header);
      this.lines.set(result.data.lines.map(editableLine));
      this.review.set(null);
      this.attested.set(false);
      await this.loadDraft(draft.data.draftId);
      this.notice.set('Bozza salvata.');
    });
  }

  // Owner choices from the resolution panel: set or clear the product/format of one draft line, with the draft version.
  protected async changeProduct(change: { lineIdentityId: string; productId: string | null; formatId: string | null }): Promise<void> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return;
    await this.run(async () => {
      const lines: ReceiptLineInput[] = draft.data.lines.map(({ lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount }) => ({
        lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount,
        ...(lineIdentityId === change.lineIdentityId
          ? { resolutionChange: true, productId: change.productId, formatId: change.formatId } : {}) }));
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      await this.client.versioned(['product', path, draft.etag, change], draft.etag,
        headers => editReceiptDraft({ ...this.client.options(), headers, path, body: { header: null, lines } }));
      await this.loadDraft(draft.data.draftId);
      this.notice.set(change.productId ? 'Prodotto collegato alla riga.' : 'Collegamento rimosso.');
    });
  }

  protected acceptProduct(event: AcceptEvent): Promise<void> {
    return this.changeProduct(event);
  }

  protected unlinkProduct(lineIdentityId: string): Promise<void> {
    return this.changeProduct({ lineIdentityId, productId: null, formatId: null });
  }

  protected useStore(storeId: string): void {
    this.setHeader('storeId', storeId);
  }

  protected async proposeLine(event: ProposeEvent): Promise<void> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return;
    await this.run(async () => {
      const body = { receiptId: this.receiptId(), draftId: draft.data.draftId, lineIdentityId: event.lineIdentityId,
        expectedDraftVersion: draft.data.draftVersion, suggestion: event.suggestion };
      try {
        await this.client.mutate(['from-line', body], undefined, headers => createProposalFromLine({ ...this.client.options(), headers, body }));
      } catch (error) {
        if (error instanceof RequestFailed && error.status !== 412) { this.feedback.set(explainProblem(error)); return; }
        throw error;
      }
      await this.loadDraft(draft.data.draftId);
      this.notice.set('Proposta creata in bozza e collegata alla riga. Inviala dalla pagina «Le mie proposte».');
      this.proposalCreated.set(true);
    });
  }

  protected async confirm(mode: 'Normal' | 'Discrepancy'): Promise<void> {
    const draft = this.draft();
    const review = this.review();
    if (!draft || !review || (mode === 'Normal' ? !this.canConfirm() : !this.canDiscrepancy() || !this.discrepancyReason().trim())) return;
    const body: ReceiptConfirmationInput = { basePublishedRevisionId: review.basePublishedRevisionId, mode,
      reason: mode === 'Discrepancy' ? this.discrepancyReason().trim() : null,
      coverageAttestation: this.attested() ? 'Ho verificato tutte le pagine e le voci di questa versione.' : null, lineage: null };
    await this.run(async () => {
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      await this.client.versioned(['confirm', path, draft.etag, body], draft.etag,
        headers => confirmReceiptDraft({ ...this.client.options(), headers, path, body }));
      this.jobId = null;
      await this.load('published');
      this.notice.set('Scontrino confermato.');
    });
  }

  protected async resolveDuplicate(): Promise<void> {
    const draft = this.draft();
    const candidate = this.candidate();
    const decision = this.duplicateDecision();
    if (!draft?.data.duplicate?.pending || !candidate || !this.duplicateReason().trim() || this.dirty()) return;
    await this.run(async () => {
      let expectedCandidateDraftVersion: DuplicateDecisionInput['expectedCandidateDraftVersion'] = null;
      if (decision === 'MergePages') {
        const { data } = await this.client.read(getApiV1ReceiptsById({ ...this.client.options(), path: { id: candidate } }));
        if (!data.workingDraftId) throw new RequestFailed(409);
        const destination = await this.client.read(readReceiptDraft({ ...this.client.options(),
          path: { receiptId: candidate, draftId: data.workingDraftId } }));
        expectedCandidateDraftVersion = destination.data.draftVersion;
      }
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      const body: DuplicateDecisionInput = { decision, candidateReceiptId: candidate,
        reason: this.duplicateReason().trim(), expectedCandidateDraftVersion };
      await this.client.mutate(['duplicate', path, draft.etag, body], draft.etag,
        headers => decideReceiptDuplicate({ ...this.client.options(), path, headers, body }));
      await this.load();
      this.notice.set('Scelta sul duplicato salvata.');
    });
  }

  protected prepare(action: Action): void {
    this.action.set(action);
    this.actionReason.set('');
  }

  protected async applyAction(): Promise<void> {
    const action = this.action();
    const document = this.document();
    const draft = this.draft();
    const reason = this.actionReason().trim();
    if (!action || !document || !reason || this.dirty()) return;
    await this.run(async () => {
      const receiptId = this.receiptId();
      const body = { reason };
      if (action === 'cancel') {
        if (!draft) return;
        const path = { receiptId, draftId: draft.data.draftId };
        await this.client.versioned([action, path, draft.etag, body], draft.etag,
          headers => cancelReceiptDraft({ ...this.client.options(), headers, path, body }));
      } else if (action === 'void') {
        await this.client.versioned([action, receiptId, document.etag, body], document.etag,
          headers => voidReceipt({ ...this.client.options(), headers, path: { receiptId }, body }));
      } else {
        const request = action === 'revision' ? reviseReceipt : reprocessReceipt;
        const { data } = await this.client.versioned([action, receiptId, document.etag, body], document.etag,
          headers => request({ ...this.client.options(), headers, path: { receiptId }, body }));
        this.jobId = data.jobId;
        this.job.set(null);
      }
      await this.load();
      if (action === 'void') this.notice.set('Scontrino annullato. Lo storico è disponibile.');
    });
  }

  private async optional<T>(request: Promise<T>): Promise<T | null> {
    try { return await request; }
    catch (error) {
      if (error instanceof RequestFailed && error.status === 404) return null;
      throw error;
    }
  }

  private linesChanged(): boolean {
    return JSON.stringify(this.lines()) !== JSON.stringify(this.draft()?.data.lines.map(editableLine));
  }

  private resetControls(): void {
    this.selection.set(null);
    this.attested.set(false);
    this.discrepancyReason.set('');
    this.duplicateDecision.set('KeepBoth');
    this.duplicateReason.set('');
    this.action.set(null);
    this.actionReason.set('');
  }

  private schedulePoll(): void {
    if (!this.destroy.destroyed) this.timer = window.setTimeout(() => void this.poll(), 1700);
  }

  private async poll(): Promise<void> {
    if (this.busy()) { this.schedulePoll(); return; }
    try {
      const draft = this.draft()?.data;
      if (!draft || draft.status !== 'Processing') return;
      const path = { receiptId: this.receiptId(), draftId: draft.draftId };
      if (this.jobId) {
        const result = await this.optional(this.client.read(readReceiptJob({ ...this.client.options(), path: { id: this.jobId } })));
        const job = result?.data;
        if (job && job.draftId === draft.draftId) this.job.set(job);
        if (!job || job.draftId !== draft.draftId) this.jobId = null;
        if (this.jobId && job && !terminalJobs.has(job.status)) { this.schedulePoll(); return; }
      }
      const result = await this.client.read(readReceiptDraft({ ...this.client.options(), path }));
      if (result.data.status === 'Processing') this.schedulePoll();
      else await this.run(async () => this.load(this.tab()));
    } catch (error) {
      if (this.destroy.destroyed) return;
      this.feedback.set(explain(error));
      if (!(error instanceof RequestFailed) || error.status === 0 || error.status >= 500) this.schedulePoll();
    }
  }

  private async run(work: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    this.proposalCreated.set(false);
    try { await work(); }
    catch (error) {
      if (error instanceof RequestFailed && error.status === 412) this.needsReload.set(true);
      this.feedback.set(explain(error));
    } finally { this.busy.set(false); }
  }
}
