import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, OnInit, signal, untracked, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { IonButton, IonIcon, IonProgressBar } from '@ionic/angular';
import { closeOutline, imageOutline } from 'ionicons/icons';
import { attestReceiptLineAmount, cancelReceiptDraft, confirmReceiptDraft, createProposalFromLine, decideReceiptDuplicate, editReceiptDraft, getApiV1ReceiptsById,
  listProposalBundles, listReceiptRevisions, previewReceiptReprocess, readReceiptDraft, recomputeReceiptResolution, readReceiptExtraction, readReceiptJob, readReceiptRevision,
  reprocessReceipt, reviseReceipt, reviewReceiptDraft, submitProposalBundle, voidReceipt } from '../api/generated/sdk.gen';
import type { DuplicateDecisionInput, ExtractionView, ReceiptAnomaly, ReceiptConfirmationInput, ReceiptDraftView, ReceiptHeaderInput,
  ReceiptHistoryResponse, ReceiptJobView, ReceiptLineInput, ReceiptLineView, ReceiptReviewResponse, ReceiptRevisionView,
  ReceiptStatusResponse, ReprocessPreviewView } from '../api/generated/types.gen';
import { Session } from '../auth/session';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { storeSection } from '../shared/receipt-link';
import { LineEvidence, ReceiptEvidence, RelatedFragments } from './receipt-evidence';
import { EditorLine, LineEdit, LineRelation, LineRow, LineState, ReceiptLines, sharedPriceToConfirm } from './receipt-lines';
import { readLineLinks } from './review-links';
import { readReviewPreferences, writeReviewPreferences } from './review-preferences';
import { ReviewSplitter } from './review-splitter';
import { anomalyExtras, isResolvedAnomaly, lineExtras, nameSourceLabels, reviewExtras } from './receipt-extras';
import { budgetLabel, extractionWarningTexts, failureDetail, incompleteBanner, jobErrorText, reasoningLabel, specialistName,
  unavailableText } from './receipt-failure';
import { explain } from './receipt-problems';
import { AcceptEvent, ProposeEvent, ProposeOutcome, ReceiptResolution } from './receipt-resolution';
import { ReceiptStore } from './receipt-store';
import { ReceiptStoreRelink } from './receipt-store-relink';

interface Versioned<T> { data: T; etag: string; }
interface SimilarSuggestion { description: string; keys: string[]; }
type Action = 'revision' | 'reprocess' | 'cancel' | 'void';
type Tab = 'draft' | 'published' | 'history';
type ReviewSection = 'anomalies' | 'items' | 'data' | 'payments';


const reviewSections: ReadonlyArray<{ id: ReviewSection; label: string; short: string }> = [
  { id: 'anomalies', label: 'Anomalie', short: 'Anomalie' },
  { id: 'items', label: 'Articoli', short: 'Articoli' },
  { id: 'data', label: 'Dati scontrino', short: 'Dati' },
  { id: 'payments', label: 'Pagamenti', short: 'Pagam.' },
];
const issueFields: Record<string, string> = {
  MissingDate: 'review-purchase-date', MissingTotal: 'review-declared-total',
  MissingCurrency: 'review-currency', UnsupportedCurrency: 'review-currency',
};
const kinds = [ ['Product', 'Prodotto'], ['Service', 'Servizio'], ['Deposit', 'Deposito'],
  ['Return', 'Reso'], ['Unknown', 'Da classificare'] ] as const;
const editableStatuses = new Set(['Draft', 'NeedsReview', 'Failed']);
/** Bozze già confermate (o sostituite da una revisione successiva): l'importo si conferma solo da una rettifica. */
const publishedStatuses = new Set(['Published', 'Superseded']);
/**
 * Motivi di revisione scritti dal sistema (revisioni non economiche): il campo `reason` contiene altrimenti il testo scritto
 * dall'utente alla conferma, mostrato così com'è.
 */
const systemRevisionReasons: Readonly<Record<string, string>> = {
  'store-relink': 'Punto vendita associato o cambiato: importi e righe invariati.',
  'catalog-relink': 'Prodotti del catalogo collegati alle righe: importi invariati.',
};

/** Testo del motivo di una revisione: mai un codice grezzo (un codice di sistema non ancora noto ha un testo generico). */
function revisionReason(reason: string | null | undefined): string {
  const text = reason?.trim();
  if (!text) return '';
  return systemRevisionReasons[text] ?? (/^[a-z]+(?:-[a-z]+)+$/.test(text) ? 'Revisione automatica senza modifiche agli importi.' : text);
}
/**
 * Testi propri della bozza: `store_chain_mismatch` qui nasce dal punto vendita scelto o dal nome dell'esercente cambiato mentre
 * un punto vendita è associato (il testo comune resta neutro, il codice esce anche da alias e proposte).
 */
const draftCodes: Readonly<Record<string, string>> = {
  store_chain_mismatch: 'Il punto vendita appartiene a un’altra insegna rispetto a quella dello scontrino. Se hai cambiato il nome dell’esercente, togli prima il punto vendita o scegline uno della nuova insegna.',
};
const terminalJobs = new Set(['Succeeded', 'Failed', 'Cancelled']);
const labels: Record<string, string> = {
  MissingDate: 'Inserisci la data dello scontrino.', MissingCurrency: 'Inserisci la valuta.',
  UnsupportedCurrency: 'Valuta non supportata.', MissingTotal: 'Inserisci il totale stampato.',
  DuplicateCandidate: 'Verifica il possibile duplicato.',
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
  NoCompliantEndpoint: 'Una parte dello scontrino non è stata letta: il modello configurato non ha endpoint conformi alla policy dati.',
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
  // ADR-36: avvisi del controllo di posizione degli importi (`ReceiptExtractionWarnings`).
  AmountAssociationUnverified: 'Per alcune righe non è stato possibile verificare sulla foto che l’importo sia stampato accanto alla voce: controlla le righe «Importo da verificare».',
  AmountFromVisualRow: 'Per alcune righe l’importo è stato preso dall’unico importo stampato sulla stessa riga: verificalo.',
  TotalFromAdjacentRow: 'Il totale è stato preso dalla riga accanto alla sua etichetta: verificalo sulla foto.',
  TileReadDisagreement: 'Due letture della stessa riga differivano solo nel testo: è stata tenuta la più completa.',
  TextCellsDisagree: 'Il testo letto di una riga differisce dalle sue colonne solo nelle parole: valgono le colonne.',
  UncitedTextOnAmountRow: 'Sulla riga di un importo c’è testo non registrato: controlla che l’importo sia della voce giusta.',
};
/** Testo generico per un codice di avviso, anomalia o motivo non ancora tradotto: mai il codice grezzo. */
const unknownLabel = 'Verifica da fare: confronta la bozza con la foto.';
const unknownReason = 'confronta la riga con la foto';
const unknownKind = 'Voce';
const paymentKinds: Record<string, string> = {
  Cash: 'Contanti', Card: 'Carta o pagamento elettronico', Voucher: 'Buono pasto', Other: 'Altro pagamento', Unknown: 'Pagamento',
};
const anomalyKinds: Record<string, string> = {
  Item: 'Prodotto', Service: 'Servizio', Deposit: 'Deposito', Return: 'Reso', Discount: 'Sconto', Rounding: 'Arrotondamento',
  AppliedPayment: 'Pagamento', Tendered: 'Contanti consegnati', Change: 'Resto', Unknown: 'Voce', Total: 'Totale',
  Date: 'Data', Time: 'Ora', Number: 'Numero documento', Currency: 'Valuta', Merchant: 'Esercente', Address: 'Indirizzo',
  Quantity: 'quantità', UnitPrice: 'prezzo unitario', VatRate: 'aliquota', LegalName: 'Ragione sociale', VatNumber: 'Partita IVA',
  Note: 'Annotazione', Info: 'Informazione', Payment: 'Pagamento', Segment: 'Sezione',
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
  ChangeWithoutTender: 'resto stampato senza contanti consegnati',
  // ADR-36: posizione dell'importo sulla foto (`ReceiptSpatialRules`, `ReceiptAnomalyReasons`, `AiEvidenceConflictCodes`).
  AmountOnForeignRow: 'l’importo è stampato sulla riga di un’altra voce: è stato scartato',
  AmountBeyondForeignRow: 'l’importo è stampato oltre la riga di un’altra voce: è stato scartato',
  CrossedAmountOrder: 'gli importi sono in un ordine diverso da quello delle descrizioni: è stato scartato',
  RowCitedByTwoEvents: 'la stessa riga stampata è attribuita a due voci: indica tu a quale appartiene l’importo',
  SpatialConflict: 'valore stampato fuori dalla riga della voce',
  EconomicRowAsNote: 'riga con un importo letta come annotazione',
  EconomicRowAsInfo: 'riga con un importo letta come informazione',
  UncitedTextOnAmountRow: 'sulla riga di un importo c’è testo non registrato: l’importo potrebbe appartenere a quella riga',
  TextCellsDisagree: 'il testo letto e le colonne della riga non coincidono',
  AmountOnlyInText: 'un importo compare nel testo letto ma non nelle colonne della riga',
  TileEconomicDisagreement: 'due letture della stessa riga riportano importi diversi',
  TileRowDuplicated: 'la stessa riga è stata letta due volte',
};

const anomalyStatusLabels: Record<string, string> = {
  Open: 'Da controllare', NeedsVerification: 'Da verificare', ResolvedManual: 'Risolta manualmente', ResolvedAuto: 'Risolta automaticamente',
};
/** Stati di `ReceiptLineView.amountAssociation` in cui il controllo di posizione segnala un problema dell'importo (ADR-36, D2). */
const amountCheckStates: ReadonlySet<string> = new Set(['Unverified', 'Conflict']);
const amountCheckHints: Readonly<Record<string, string>> = {
  Unverified: 'Sulla foto non è stato possibile verificare che questo importo sia stampato accanto alla voce.',
  Conflict: 'Sulla foto questo importo risulta stampato in una posizione che non corrisponde alla voce.',
};
/**
 * Riga senza problemi segnalati, ma con la pubblicazione automatica dei prezzi sospesa dal server (addendum ADR-36 del
 * 2026-12-09): l'importo letto diventa un prezzo condiviso solo dopo la conferma del proprietario, una riga alla volta.
 */
const amountSuspendedHint = 'La condivisione automatica dei prezzi è sospesa: questo importo entra nei prezzi osservati solo se lo confronti con la foto e lo confermi. Lo scontrino si conferma anche senza.';
/** Testi propri della conferma dell'importo di una riga; gli altri codici vengono dal catalogo comune di `shared/problems`. */
const attestationCodes: Readonly<Record<string, string>> = {
  not_found: 'La riga non esiste più in questa bozza. Ricarica lo scontrino.',
};
/** Errori dopo i quali lo stato mostrato è vecchio: la bozza si rilegge prima di mostrare il messaggio. */
const staleAttestationCodes: ReadonlySet<string> = new Set(['amount_attestation_not_required', 'amount_required', 'not_found']);

function editableLine(row: ReceiptLineView): EditorLine {
  const { lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount } = row;
  return { key: lineIdentityId, lineIdentityId, description, kind, quantity, saleUnit, unitPrice, lineAmount, source: row };
}

function decimal(value: string | null): string | null {
  return value?.trim().replace(',', '.') || null;
}

@Component({
  selector: 'receipt-detail',
  imports: [DatePipe, FormsModule, IonButton, IonIcon, IonProgressBar, NgTemplateOutlet, ReceiptEvidence, ReceiptLines, ReceiptResolution,
    ReceiptStore, ReceiptStoreRelink, ReviewSplitter, RouterLink],
  providers: [ApiClient],
  templateUrl: './receipt-detail.html',
  styleUrls: ['./receipts.css', './receipt-detail.css'],
  host: {
    '[class.fixed-layout]': 'workspaceShown()',
    '[class.compact]': 'compact()',
    '(document:keydown)': 'shortcut($event)',
  },
})
export class ReceiptDetail implements OnInit {
  private readonly client = inject(ApiClient);
  private readonly session = inject(Session);
  private readonly destroy = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly desktopMedia = window.matchMedia('(min-width: 64rem)');
  private readonly mobileMedia = window.matchMedia('(max-width: 47.99rem)');
  private readonly selectedReviewSection = signal<{ draftId: string; section: ReviewSection } | null>(null);
  private timer?: number;
  private jobId: string | null = null;
  readonly receiptId = input.required<string>();
  readonly initialJobId = input<string | null>(null);
  /** Sezione da aprire all'arrivo (parametro `sezione` dell'URL): oggi solo {@link storeSection}. */
  readonly section = input<string | null>(null);
  private readonly injector = inject(Injector);
  private readonly storePanel = viewChild(ReceiptStore);
  private readonly relinkPanel = viewChild(ReceiptStoreRelink);
  private sectionHandled = false;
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
  // Righe la cui descrizione è stata toccata dall'utente (le altre mostrano il nome calcolato senza cambiare il valore inviato).
  protected readonly touched = signal<ReadonlySet<string>>(new Set());
  protected readonly similar = signal<SimilarSuggestion[]>([]);
  protected readonly curator = computed(() => !!this.session.principal()?.capabilities.includes('CatalogCurator'));
  protected readonly createProposal = (event: ProposeEvent) => this.proposeLine(event);
  protected readonly needsReload = signal(false);
  protected readonly selection = signal<{ id: string } | null>(null);
  private readonly preferences = readReviewPreferences();
  /** Larghezza del pannello originale (25–65 %), ricordata per browser. */
  protected readonly ratio = signal(this.preferences.ratio);
  /** Densità compatta (righe da 32 px, predefinita) o comoda (40 px), ricordata per browser. */
  protected readonly compact = signal(this.preferences.compact);
  /** Filtro «Da verificare», ricordato per browser. */
  protected readonly flaggedOnly = signal(this.preferences.flaggedOnly);
  /** Immagine nel pannello: normalizzata per default quando esiste, originale se scelto (contratto C). */
  protected readonly imageView = signal(this.preferences.imageView);
  /** Detail opened by the last Alt+Shift step: closed when the next step moves on. */
  private steppedOpen: string | null = null;
  protected readonly wideReview = signal(this.desktopMedia.matches);
  /** Smartphone: elenco a due righe e foglio dal basso al posto della tabella. */
  protected readonly mobile = signal(this.mobileMedia.matches);
  protected readonly showEvidenceMarks = signal(true);
  /** Righe con il dettaglio aperto. */
  protected readonly expanded = signal<ReadonlySet<string>>(new Set());
  /** Riga sotto il puntatore nell'elenco: si accende anche sulla foto. */
  protected readonly hoverLine = signal<string | null>(null);
  protected readonly readNoteOpen = signal(false);
  protected readonly confirmOpen = signal(false);
  protected readonly moreOpen = signal(false);
  private readonly linesPanel = viewChild(ReceiptLines);
  private readonly toolbar = viewChild<ElementRef<HTMLElement>>('toolbar');
  private readonly confirmPopover = viewChild<ElementRef<HTMLElement>>('confirmPopover');
  private readonly actionDialog = viewChild<ElementRef<HTMLDialogElement>>('actionDialog');
  private popoverTrigger: HTMLElement | null = null;
  protected readonly reviewSections = reviewSections;
  protected readonly issueFields = issueFields;
  protected readonly paymentKinds = paymentKinds;
  protected readonly revisionReason = revisionReason;
  protected readonly icons = { closeOutline, imageOutline };
  protected readonly attested = signal(false);
  protected readonly discrepancyReason = signal('');
  protected readonly candidate = signal('');
  protected readonly duplicateDecision = signal('KeepBoth');
  protected readonly duplicateReason = signal('');
  protected readonly action = signal<Action | null>(null);
  protected readonly manualEntry = signal(false);
  protected readonly preview = signal<ReprocessPreviewView | null>(null);
  protected readonly previewState = signal<'idle' | 'loading' | 'error'>('idle');
  protected readonly incompleteBanner = incompleteBanner;
  protected readonly jobErrorText = jobErrorText;
  protected readonly specialistName = specialistName;
  protected readonly reasoningLabel = reasoningLabel;
  protected readonly budgetLabel = budgetLabel;
  protected readonly unavailableText = unavailableText;
  protected readonly actionReason = signal('');
  protected readonly kinds = kinds;
  protected readonly editable = computed(() => editableStatuses.has(this.draft()?.data.status ?? ''));
  protected readonly extractionFailure = computed(() => this.draft()?.data.extractionFailure ?? this.job()?.failure ?? null);
  protected readonly failureCode = computed(() => this.draft()?.data.extractionErrorCode ?? this.job()?.errorCode
    ?? this.extractionFailure()?.failureCode ?? null);
  protected readonly failureDetail = computed(() => failureDetail(this.extractionFailure()));
  /** Estrazione non riuscita e ancora nessuna riga: stato a sé, non la revisione ordinaria con un elenco vuoto. */
  protected readonly failedView = computed(() => {
    const draft = this.draft()?.data;
    return !!draft && draft.status === 'Failed' && !draft.lines.length && !this.manualEntry();
  });
  protected readonly extractionFailed = computed(() => this.draft()?.data.extractionOutcome === 'Failed');
  protected readonly incomplete = computed(() => this.draft()?.data.extractionOutcome === 'Incomplete');
  protected readonly itemPublished = computed(() => this.document()?.data.publishedRevisionId != null);
  protected readonly dirty = computed(() => {
    const base = this.draft()?.data;
    return !!base && (JSON.stringify(this.header()) !== JSON.stringify(base.header) || this.linesChanged());
  });
  protected readonly lineSources = computed<LineEvidence[]>(() => this.extraction()?.review.lineSources ?? []);
  protected readonly resolution = computed(() => this.extraction()?.review.resolution ?? null);
  protected readonly resolutionLocked = computed(() => !this.editable() || this.dirty() || this.busy() || this.needsReload());
  protected readonly anomalies = computed<ReceiptAnomaly[]>(() => this.extraction()?.review.anomalies ?? []);

  // Solo le anomalie ancora aperte (o da verificare) sono attive; quelle risolte e i warning storici stanno in sezioni a parte.
  protected readonly openAnomalies = computed(() => this.anomalies().filter(anomaly => !isResolvedAnomaly(anomaly)));
  protected readonly resolvedAnomalies = computed(() => this.anomalies().filter(anomaly => isResolvedAnomaly(anomaly)));
  protected readonly originalWarnings = computed(() => this.extraction()?.review.warnings ?? []);
  protected readonly hasActiveWarnings = computed(() => reviewExtras(this.extraction()?.review).activeWarnings != null);
  // IncompleteCoverage resta visibile (lettura incompleta); un avviso con lo stesso codice di un'anomalia di conferma non si ripete.
  protected readonly activeWarnings = computed(() => {
    const issueCodes = new Set(this.review()?.issues.map(issue => issue.code) ?? []);
    return (reviewExtras(this.extraction()?.review).activeWarnings ?? this.originalWarnings()).filter(warning => !issueCodes.has(warning));
  });
  protected readonly hasActiveIssues = computed(() => !!this.review()?.issues.length || this.activeWarnings().length > 0
    || this.openAnomalies().length > 0 || this.job()?.status === 'Failed');
  protected readonly hasIssueSections = computed(() => this.hasActiveIssues() || this.resolvedAnomalies().length > 0
    || (this.hasActiveWarnings() && this.originalWarnings().length > 0));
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
  /** Collegamenti visivi sconto/dettaglio quantità → articolo (contratto B), letti in modo tollerante. */
  protected readonly lineLinks = computed(() => {
    // A link whose article is not a line of this draft (stale extraction, removed line) is never shown or selectable (S6).
    const keys = new Set(this.lines().map(line => line.key));
    return readLineLinks(this.extraction()?.review).filter(link => keys.has(link.lineIdentityId));
  });
  /**
   * Frammenti che si accendono insieme a una riga senza esserne la fonte: annotazioni stampate sotto l'articolo, sconti e dettagli
   * quantità collegati. Il collegamento vale nei due sensi: la riga collegata (lo sconto) accende anche l'articolo.
   */
  protected readonly relatedFragments = computed<RelatedFragments>(() => {
    const result = new Map<string, string[]>();
    const add = (lineId: string, fragmentIds: readonly string[]) => {
      const current = result.get(lineId) ?? [];
      result.set(lineId, [...new Set([...current, ...fragmentIds])]);
    };
    const sources = new Map(this.lineSources().map(source => [source.lineIdentityId, source.fragmentIds]));
    for (const row of this.extraction()?.review.lineAnnotations ?? []) add(row.lineIdentityId, row.fragmentIds);
    for (const link of this.lineLinks()) {
      const linked = link.linkedLineIdentityId;
      add(link.lineIdentityId, [...link.fragmentIds, ...(linked ? sources.get(linked) ?? [] : [])]);
      if (linked) add(linked, [...link.fragmentIds, ...sources.get(link.lineIdentityId) ?? []]);
    }
    return result;
  });
  // Badge della scheda Anomalie: conta solo ciò che richiede ancora un intervento.
  // Le anomalie risolte e i warning storici del ciclo di vita X3 non gonfiano il contatore.
  protected readonly anomalyCount = computed(() => (this.review()?.issues.length ?? 0)
    + this.activeWarnings().length + this.openAnomalies().length
    + Number(!!this.draft()?.data.duplicate?.pending) + Number(this.job()?.status === 'Failed'));
  private readonly defaultReviewSection = computed<ReviewSection>(() => this.anomalyCount() ? 'anomalies' : 'items');
  protected readonly reviewSection = computed(() => {
    const selected = this.selectedReviewSection();
    return selected && selected.draftId === this.draft()?.data.draftId ? selected.section : this.defaultReviewSection();
  });
  protected readonly paymentIssues = computed(() => this.review()?.issues
    .filter(issue => issue.code === 'IncompletePayments' || issue.code === 'PaymentMismatch') ?? []);

  /** Voci nell'ordine dello scontrino (sequenza del server); le righe nuove in fondo, nell'ordine di inserimento. */
  private readonly orderedLines = computed(() => this.lines().map((line, index) => ({ line, index }))
    .sort((a, b) => (a.line.source ? Number(a.line.source.sequence) : Infinity) - (b.line.source ? Number(b.line.source.sequence) : Infinity)
      || a.index - b.index).map(item => item.line));
  /** Vista di ogni voce per l'elenco: stato, testi e collegamenti calcolati qui, l'elenco non decide nulla. */
  protected readonly rows = computed<LineRow[]>(() => {
    const ordered = this.orderedLines();
    const positions = new Map(ordered.map((line, index) => [line.key, index + 1]));
    const printed = new Map((this.extraction()?.fragments ?? []).map(fragment => [fragment.id, fragment.rawText]));
    const texts = (ids: readonly string[]) => ids.flatMap(id => printed.get(id) ?? []).join(' · ');
    const relations = new Map<string, LineRelation[]>();
    const relate = (key: string, relation: LineRelation) => relations.set(key, [...relations.get(key) ?? [], relation]);
    for (const link of this.lineLinks()) {
      const linked = link.linkedLineIdentityId && positions.has(link.linkedLineIdentityId) ? link.linkedLineIdentityId : null;
      relate(link.lineIdentityId, { kind: link.kind, label: link.kind === 'Discount' ? 'Sconto collegato' : 'Dettaglio quantità',
        text: texts(link.fragmentIds), target: linked, position: linked ? positions.get(linked) ?? null : null });
      if (linked) relate(linked, { kind: 'Article', label: 'Collegata all’articolo, riga', text: '', target: link.lineIdentityId,
        position: positions.get(link.lineIdentityId) ?? null });
    }
    const currency = this.header()?.currency;
    const editable = this.editable();
    return ordered.map(line => {
      const badge = this.nameBadge(line);
      const needsCheck = this.needsAmountCheck(line);
      return {
        key: line.key, position: positions.get(line.key) ?? 0, line, name: this.shownName(line), badge,
        ai: badge === nameSourceLabels['Ai'], flagged: this.isFlagged(line), state: this.lineState(line), printed: this.printed(line),
        check: needsCheck ? { warn: this.amountSuspect(line),
          title: this.amountSuspect(line) ? 'Importo da verificare' : sharedPriceToConfirm,
          hint: this.amountCheckHint(line), amount: this.amount(line.source?.lineAmount, currency), shared: this.sharedPriceText(line, currency),
          mode: !editable ? (publishedStatuses.has(this.draft()?.data.status ?? '') ? 'published' : 'readonly') : !line.source?.lineAmount ? 'missing' : this.amountEdited(line) ? 'edited' : 'attest' } : null,
        adjustmentHeld: line.source?.sharedPriceHeldForAdjustment === true,
        anomalies: (this.lineAnomalies().get(line.key) ?? []).map(ref => ({ index: ref.index, text: this.anomalyDetail(ref.anomaly) })),
        notes: this.annotations().get(line.key) ?? [],
        relations: relations.get(line.key) ?? [],
        product: line.source?.productId ? 'Prodotto collegato al catalogo' : null,
        amountText: this.amount(line.lineAmount, currency), unitPriceText: this.amount(line.unitPrice, currency),
      };
    });
  });
  protected readonly flaggedCount = computed(() => this.rows().filter(row => row.flagged).length);
  protected readonly visibleRows = computed(() => this.flaggedOnly() ? this.rows().filter(row => row.flagged) : this.rows());
  /** Posizione della riga selezionata fra quelle visibili («i/N»), 0 se nessuna. */
  protected readonly position = computed(() => this.visibleRows().findIndex(row => row.key === this.selection()?.id) + 1);
  /** Revisione a tutta altezza su desktop (barra pagina, pannelli con scorrimento proprio). */
  protected readonly workspaceShown = computed(() => this.tab() === 'draft'
    ? !!this.draft() && this.draft()?.data.status !== 'Processing' && !this.failedView() && !!this.header()
    : this.tab() === 'published' && !!this.publication());
  /** Stato dello scontrino nella barra della pagina: testo completo e forma breve per lo smartphone. */
  protected readonly documentStatus = computed(() => {
    const data = this.document()?.data;
    if (data?.status === 'Voided') return { text: 'Annullato', short: 'Annullato', tone: null };
    if (data?.workingDraftId && this.failedView()) return { text: 'Estrazione non riuscita', short: 'Errore', tone: 'error' };
    if (data?.workingDraftId) return { text: 'Bozza aperta', short: 'Bozza', tone: 'warning' };
    if (data?.publishedRevisionId) return { text: 'Confermato', short: 'Confermato', tone: 'success' };
    return { text: 'Senza bozza', short: 'Senza bozza', tone: null };
  });
  /** Le azioni sullo scontrino del menu «Altro» (stesse condizioni della sezione in fondo alla pagina). */
  protected readonly lifecycle = computed(() => !!this.document()?.data.status && this.document()?.data.status !== 'Voided');
  /** Stato della bozza rispetto alla conferma: lo stesso testo del vecchio piede, ora nel popover e come descrizione di «Conferma». */
  protected readonly confirmStatus = computed(() => {
    const review = this.review();
    if (this.needsReload()) return 'Ricarica lo scontrino per continuare.';
    if (this.dirty()) return 'Modifiche da salvare per ricalcolare la quadratura.';
    if (this.draft()?.data.duplicate?.pending) return 'Valuta il possibile duplicato prima di confermare.';
    if (review && !review.coverageComplete && !this.attested() && !this.canDiscrepancy()) return 'Verifica tutte le pagine e le voci.';
    if (this.canDiscrepancy() && !this.discrepancyReason().trim()) return 'Indica il motivo dello scostamento.';
    if (!this.canConfirm() && !this.canDiscrepancy() && this.anomalyCount()) return 'Controlla le anomalie prima di confermare.';
    if (this.editable() && !this.busy()) return 'Bozza salvata';
    return '';
  });
  /** Righe del riconoscimento prodotti che chiedono attenzione (stesso criterio del pannello di riconoscimento). */
  protected readonly resolutionPending = computed(() => {
    const entries = new Map((this.resolution()?.lines ?? []).map(entry => [entry.lineIdentityId, entry]));
    return (this.draft()?.data.lines ?? []).filter(line => {
      const entry = entries.get(line.lineIdentityId);
      return (line.productId != null || line.kind === 'Product' || line.kind === 'Unknown')
        && (!line.productId || !!entry?.needsReview || !!entry?.stale);
    }).length;
  });
  protected readonly canSave = computed(() => this.editable() && this.dirty() && !this.busy() && !this.needsReload());
  protected readonly canConfirm = computed(() => {
    const review = this.review();
    if (!review || !this.editable() || this.dirty() || this.needsReload() || this.draft()?.data.duplicate?.pending) return false;
    return review.canConfirmNormally || (this.attested() && review.computedDue !== null
      && review.issues.every(issue => issue.code === 'IncompleteCoverage' || issue.severity === 'Warning'));
  });
  /** Perché «Conferma scontrino» è disattivato: motivi leggibili, senza duplicati. */
  protected readonly confirmBlockers = computed(() => {
    const review = this.review();
    if (!review || !this.editable() || this.canConfirm() || this.canDiscrepancy()) return [];
    const reasons: string[] = [];
    if (this.dirty()) reasons.push('Salva le modifiche alla bozza.');
    if (this.needsReload()) reasons.push('Ricarica lo scontrino: è cambiato nel frattempo.');
    if (this.draft()?.data.duplicate?.pending) reasons.push('Decidi sul possibile duplicato.');
    for (const issue of review.issues) {
      if (issue.severity === 'Warning') continue;
      if (issue.code === 'IncompleteCoverage') {
        if (!this.attested()) reasons.push('Spunta «Ho verificato tutte le pagine e le voci».');
        continue;
      }
      reasons.push(this.issueLabel(issue.code));
    }
    if (review.computedDue === null && this.attested()) reasons.push('Il totale calcolato non è disponibile: controlla gli importi delle righe.');
    return [...new Set(reasons)];
  });
  protected readonly canDiscrepancy = computed(() => {
    const review = this.review();
    return !!review?.canConfirmWithException && review.mayConfirmDiscrepancy && !this.canConfirm() && !this.dirty()
      && !this.needsReload() && !this.draft()?.data.duplicate?.pending
      && review.issues.some(issue => issue.code !== 'IncompleteCoverage' && issue.severity === 'Review');
  });

  constructor() {
    const resizeReview = (event: MediaQueryListEvent) => {
      if (event.matches) this.host.nativeElement.querySelector<HTMLDialogElement>('.review-photo')?.close();
      this.wideReview.set(event.matches);
    };
    const resizeList = (event: MediaQueryListEvent) => this.mobile.set(event.matches);
    this.desktopMedia.addEventListener('change', resizeReview);
    this.mobileMedia.addEventListener('change', resizeList);
    // Altezza della barra della revisione: nelle viste con scorrimento di pagina l'intestazione della tabella le resta sotto.
    const toolbars = new ResizeObserver(entries => {
      for (const entry of entries) this.host.nativeElement.style.setProperty('--review-toolbar-h', `${Math.round(entry.target.getBoundingClientRect().height)}px`);
    });
    effect(() => {
      toolbars.disconnect();
      const toolbar = this.toolbar()?.nativeElement;
      if (toolbar) toolbars.observe(toolbar);
    });
    this.destroy.onDestroy(() => {
      window.clearTimeout(this.timer);
      this.desktopMedia.removeEventListener('change', resizeReview);
      this.mobileMedia.removeEventListener('change', resizeList);
      toolbars.disconnect();
    });

    effect(() => writeReviewPreferences({ ratio: this.ratio(), compact: this.compact(), flaggedOnly: this.flaggedOnly(),
      imageView: this.imageView() }));

    // Il pannello delle azioni sullo scontrino è un dialogo modale: si apre con l'azione scelta e si chiude quando l'azione si azzera.
    effect(() => {
      const dialog = this.actionDialog()?.nativeElement;
      const open = !!this.action();
      untracked(() => {
        if (!dialog) return;
        if (open && !dialog.open) {
          afterNextRender({ write: () => {
            if (!this.action() || dialog.open) return;
            dialog.showModal();
            dialog.querySelector<HTMLElement>('h2')?.focus();
          } }, { injector: this.injector });
        } else if (!open && dialog.open) dialog.close();
      });
    });

    // Il collegamento diretto si applica una volta per valore del parametro, appena lo scontrino è caricato. Vale come gestito
    // solo se un pannello si è davvero aperto: dopo un caricamento parziale (bozza o revisione non lette) si riprova al successivo.
    effect(() => {
      const wanted = this.section() === storeSection;
      const ready = !!this.document() && !this.busy();
      untracked(() => {
        if (!wanted) this.sectionHandled = false;
        else if (ready && !this.sectionHandled) this.sectionHandled = this.openStoreSection();
      });
    });

    effect(() => {
      const draft = this.draft()?.data;
      if (!draft || draft.status === 'Processing' || this.busy() || this.selectedReviewSection()?.draftId === draft.draftId) return;
      this.selectedReviewSection.set({ draftId: draft.draftId, section: this.defaultReviewSection() });
      this.showEvidenceMarks.set(true);
    });
  }

  ngOnInit(): void {
    this.jobId = this.initialJobId();
    void this.reload();
  }

  protected label(value: string): string { return labels[value] ?? extractionWarningTexts[value] ?? unknownLabel; }

  /** Testo di un'anomalia di conferma: `IncompleteCoverage` qui significa attestazione di copertura mancante, non lettura incompleta. */
  protected issueLabel(code: string): string {
    return code === 'IncompleteCoverage' ? 'Copertura delle voci da verificare: spunta «Ho verificato tutte le pagine e le voci».' : this.label(code);
  }

  /** Testi distinti di un elenco di codici: più codici non ancora tradotti non ripetono lo stesso testo generico. */
  protected labelsOf(codes: readonly string[]): string[] { return [...new Set(codes.map(code => this.label(code)))]; }


  protected paymentKind(kind: string): string { return paymentKinds[kind] ?? kind; }

  protected selectReviewSection(section: ReviewSection, fieldId?: string): void {
    const draftId = this.draft()?.data.draftId;
    if (draftId) this.selectedReviewSection.set({ draftId, section });
    if (fieldId) window.requestAnimationFrame(() => {
      this.host.nativeElement.querySelector<HTMLElement>(`#${fieldId}`)?.focus();
    });
  }

  protected moveReviewTab(event: KeyboardEvent, section: ReviewSection): void {
    const index = this.reviewSections.findIndex(item => item.id === section);
    const length = this.reviewSections.length;
    const target = event.key === 'Home' ? 0 : event.key === 'End' ? length - 1
      : event.key === 'ArrowLeft' ? (index - 1 + length) % length
      : event.key === 'ArrowRight' ? (index + 1) % length : -1;
    const next = this.reviewSections[target];
    if (!next) return;
    event.preventDefault();
    this.selectReviewSection(next.id, `review-tab-${next.id}`);
  }

  protected lineForIssue(entityId: string | null): string | undefined {
    return entityId ? this.lines().find(line => line.source?.lineVersionId === entityId)?.key : undefined;
  }

  protected openPhoto(): void {
    const dialog = this.host.nativeElement.querySelector<HTMLDialogElement>('.review-photo');
    if (!dialog || dialog.open || this.wideReview()) return;
    dialog.showModal();
    window.requestAnimationFrame(() => {
      dialog.querySelector('.selected-mark')?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    });
  }

  protected selectPhotoLine(key: string, dialog: HTMLDialogElement): void {
    if (!this.wideReview()) dialog.close();
    this.chooseLine(key, true);
  }


  protected anomalyTitle(anomaly: ReceiptAnomaly): string {
    const [kind = '', field] = anomaly.eventKind.split('.');
    const subject = `${anomalyKinds[kind] ?? unknownKind}${field ? ` · ${anomalyKinds[field] ?? unknownKind}` : ''}`;
    switch (anomaly.code) {
      case 'AmountAssociationConflict': return `Importo da verificare: ${subject}`;
      case 'TileMergeConflict': return 'Due letture della stessa riga non coincidono';
      case 'DroppedEvent': return `Riga non registrata: ${subject}`;
      case 'DroppedField': return `Dato non registrato: ${subject}`;
      case 'UncoveredAmount': return 'Importo stampato non associato a una voce';
      case 'UnreadAmount': return `Importo illeggibile: ${subject}`;
      case 'UncitedRow': return 'Riga stampata non registrata';
      case 'BudgetExhaustedSegment':
        return `Parte non letta: pagina ${Number(anomaly.pageIndex) + 1}, sezione ${Number(anomaly.segmentIndex) + 1}`;
      default: return unknownLabel;
    }
  }

  protected anomalyStatus(anomaly: ReceiptAnomaly): string | null {
    const status = anomalyExtras(anomaly).status;
    return status && status !== 'Open' ? anomalyStatusLabels[status] ?? null : null;
  }

  protected anomalyLine(anomaly: ReceiptAnomaly): string | null {
    const id = anomalyExtras(anomaly).lineIdentityId;
    return id && this.lines().some(line => line.key === id) ? id : null;
  }

  protected anomalyDetail(anomaly: ReceiptAnomaly): string {
    const reason = anomalyReasons[anomaly.reason] ?? unknownReason;
    return anomaly.amountText ? `Importo stampato ${anomaly.amountText} · ${reason}` : reason;
  }

  /**
   * La riga attende la parola del proprietario sull'importo prima di poter diventare un prezzo condiviso: lo decide il server
   * (`amountAttestationAvailable`, secondo la modalità di pubblicazione del deploy), mai dedotto dal client.
   */
  protected needsAmountCheck(line: EditorLine): boolean {
    return line.source?.amountAttestationAvailable === true;
  }

  /** Il controllo di posizione ha segnalato l'importo (non solo la sospensione): la riga è da controllare anche per lo scontrino. */
  protected amountSuspect(line: EditorLine): boolean {
    return this.needsAmountCheck(line) && amountCheckStates.has(line.source?.amountAssociation ?? '');
  }

  protected amountCheckHint(line: EditorLine): string {
    return amountCheckHints[line.source?.amountAssociation ?? ''] ?? amountSuspendedHint;
  }

  /**
   * Prezzo che la conferma renderebbe condiviso, con importo, quantità e unità scelti dal server (`sharedPrice`): il client li
   * mostra soltanto. Senza quantità documentata il prezzo resta privato anche dopo la conferma.
   */
  protected sharedPriceText(line: EditorLine, currency?: string | null): string | null {
    const shared = line.source?.sharedPrice;
    if (!shared) return null;
    const amount = this.amount(shared.amount, currency);
    return shared.quantity
      ? `Prezzo condiviso dopo la conferma: ${amount} per ${shared.quantity.replace('.', ',')} ${shared.saleUnit ?? ''}`.trim() + '. Controlla anche quantità e unità.'
      : `Prezzo condiviso dopo la conferma: ${amount}, ma la quantità non è indicata: senza quantità il prezzo resta privato.`;
  }

  protected isAmountAttested(line: EditorLine): boolean { return line.source?.amountAssociation === 'Attested'; }

  /** La conferma riguarda l'importo salvato: senza importo letto non c'è nulla da confermare (il server risponderebbe 422). */
  protected canAttestAmount(line: EditorLine): boolean {
    return this.editable() && this.needsAmountCheck(line) && !!line.source?.lineAmount;
  }

  /** L'importo nel modulo è diverso da quello salvato: va salvato prima, la conferma si riferisce a quello già in bozza. */
  protected amountEdited(line: EditorLine): boolean { return (line.lineAmount ?? '') !== (line.source?.lineAmount ?? ''); }

  /** Anomalie ancora aperte collegate a una riga per identità, con la posizione nell'elenco delle anomalie aperte. */
  protected readonly lineAnomalies = computed(() => {
    const result = new Map<string, { index: number; anomaly: ReceiptAnomaly }[]>();
    this.openAnomalies().forEach((anomaly, index) => {
      const id = anomalyExtras(anomaly).lineIdentityId;
      if (id) result.set(id, [...result.get(id) ?? [], { index, anomaly }]);
    });
    return result;
  });

  protected showAnomaly(index: number): void {
    this.selectReviewSection('anomalies', `anomaly-${index}`);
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
    this.similar.set([]);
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
    this.touched.set(new Set());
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

  /** Valuta in maiuscolo; il simbolo € diventa EUR, che è il codice atteso dal server. */
  protected setCurrency(value: string | null): void {
    const text = (value ?? '').trim().toUpperCase();
    this.setHeader('currency', text === '€' ? 'EUR' : text);
  }

  protected validCurrency(value: string | null | undefined): boolean {
    return !!value && /^[A-Z]{3}$/.test(value);
  }

  protected setLine<K extends keyof ReceiptLineInput>(key: string, field: K, value: ReceiptLineInput[K]): void {
    this.lines.update(lines => lines.map(line => line.key === key ? { ...line, [field]: value || null } : line));
  }

  protected setDescription(key: string, value: string): void {
    this.touched.update(current => new Set(current).add(key));
    this.setLine(key, 'description', value);
  }

  /** Nome mostrato nel campo: quello digitato dall'utente, altrimenti il nome calcolato (il valore inviato non cambia). */
  protected shownName(line: EditorLine): string {
    if (this.touched().has(line.key)) return line.description ?? '';
    return lineExtras(line.source).displayName || line.description || line.source?.rawText || '';
  }

  protected nameBadge(line: EditorLine): string | null {
    if (this.touched().has(line.key)) return nameSourceLabels['Manual'] ?? null;
    return nameSourceLabels[lineExtras(line.source).nameSource ?? ''] ?? null;
  }

  protected printed(line: EditorLine): string | null { return line.source?.rawText ?? null; }

  protected addLine(): void {
    const key = crypto.randomUUID();
    this.lines.update(lines => [...lines, { key, lineIdentityId: null, description: null, kind: 'Product',
      quantity: null, saleUnit: null, unitPrice: null, lineAmount: null }]);
    this.chooseLine(key, true);
  }

  protected removeLine(key: string): void {
    this.lines.update(lines => lines.filter(line => line.key !== key));
    if (this.selection()?.id === key) this.selection.set(null);
    this.expanded.update(open => { const next = new Set(open); next.delete(key); return next; });
  }

  /**
   * Seleziona una riga. Con `reveal` apre la scheda Articoli, toglie il filtro se la riga era nascosta, la porta in vista dentro
   * il proprio pannello e le dà il fuoco (prima cella o voce dell'elenco).
   */
  protected chooseLine(key: string, reveal = false, focus = true): void {
    // Only a key of a line of this draft: never an event object or a stale or foreign identity (review B2, S6).
    if (typeof key !== 'string' || !this.lines().some(line => line.key === key)) return;
    if (this.selection()?.id !== key) this.selection.set({ id: key });
    if (!reveal) return;
    this.selectReviewSection('items');
    if (this.flaggedOnly() && !this.visibleRows().some(row => row.key === key)) this.flaggedOnly.set(false);
    this.linesPanel()?.reveal(key, focus);
    if (!this.linesPanel()) afterNextRender({ write: () => this.linesPanel()?.reveal(key, focus) }, { injector: this.injector });
  }

  /** Riga successiva o precedente fra quelle visibili; con `flaggedOnly` solo fra quelle da verificare, con il dettaglio aperto. */
  protected step(direction: 1 | -1, flaggedOnly = false, focus = true): void {
    const visible = this.visibleRows();
    const candidates = flaggedOnly ? visible.filter(row => row.flagged) : visible;
    if (!candidates.length) return;
    const current = this.selection()?.id;
    let index = candidates.findIndex(row => row.key === current);
    if (index < 0) {
      // La riga selezionata non è fra le candidate: si parte dalla sua posizione nell'ordine dello scontrino.
      const at = this.rows().find(row => row.key === current)?.position ?? 0;
      index = direction > 0 ? candidates.findIndex(row => row.position > at) - 1 : candidates.findIndex(row => row.position >= at);
      if (direction > 0 && index < -1) index = candidates.length - 1;
      if (direction < 0 && index < 0) index = candidates.length;
    }
    const next = candidates[Math.min(candidates.length - 1, Math.max(0, index + direction))];
    if (!next) return;
    // The detail opened by the previous step closes: only the row reached stays open (nit 3).
    if (flaggedOnly && !this.mobile()) {
      const previous = this.steppedOpen;
      this.expanded.update(open => { const set = new Set(open); if (previous && previous !== next.key) set.delete(previous); return set.add(next.key); });
      this.steppedOpen = next.key;
    }
    this.chooseLine(next.key, true, focus);
  }

  protected toggleDetail(key: string): void {
    this.expanded.update(open => {
      const next = new Set(open);
      if (!next.delete(key)) next.add(key);
      return next;
    });
    if (this.selection()?.id !== key) this.selection.set({ id: key });
    if (this.expanded().has(key)) this.linesPanel()?.reveal(key, false);
  }

  protected toggleFilter(): void {
    this.flaggedOnly.update(value => !value);
    this.selectReviewSection('items');
  }

  /** «Mostra nella foto»: ricentra il riquadro anche se la riga era già selezionata; su smartphone e tablet apre la foto. */
  protected showInPhoto(key: string): void {
    this.selection.set({ id: key });
    if (!this.wideReview()) this.openPhoto();
  }

  protected editLine(edit: LineEdit): void { this.setLine(edit.key, edit.field, edit.value); }

  /** Stato della prima colonna, nello stesso ordine di priorità dei criteri di {@link isFlagged}. */
  private lineState(line: EditorLine): LineState | null {
    const source = line.source;
    if (!source) return { symbol: '+', tone: 'warn', text: 'Nuova riga da salvare' };
    if (source.kind === 'Unknown') return { symbol: '?', tone: 'unknown', text: 'Tipo da classificare' };
    if (!source.lineAmount) return { symbol: '!', tone: 'warn', text: 'Importo mancante' };
    if (this.amountSuspect(line)) return { symbol: '!', tone: 'warn', text: 'Importo da verificare' };
    if (!(source.description || source.rawText)) return { symbol: '!', tone: 'warn', text: 'Descrizione mancante' };
    if (this.review()?.issues.some(issue => issue.entityId === source.lineVersionId)) return { symbol: '!', tone: 'warn', text: 'Riga da verificare' };
    if (this.isAmountAttested(line)) return { symbol: '✓', tone: 'ok', text: 'Importo confermato' };
    // Sospensione della pubblicazione automatica: non è un problema della riga, quindi non la segnala fra quelle da controllare.
    if (this.needsAmountCheck(line)) return { symbol: 'i', tone: 'info', text: sharedPriceToConfirm };
    return null;
  }

  protected openPopover(popover: HTMLElement, trigger: HTMLElement): void {
    if (popover.matches(':popover-open')) { popover.hidePopover(); return; }
    this.popoverTrigger = trigger;
    // Su desktop si apre sotto il pulsante, allineato a destra; su smartphone il CSS lo trasforma in un foglio dal basso.
    if (!this.mobile()) {
      const box = trigger.getBoundingClientRect();
      popover.style.inset = `${Math.round(box.bottom + 6)}px ${Math.max(8, Math.round(window.innerWidth - box.right))}px auto auto`;
    } else {
      popover.style.inset = '';
    }
    popover.showPopover();
    const target = popover.querySelector<HTMLElement>(':is(input, textarea, select, button):not(:disabled)')
      ?? popover.querySelector<HTMLElement>('h2[tabindex]');
    target?.focus();
  }

  /** Chiusura di un popover: il fuoco torna al pulsante che l'ha aperto, se non è già andato altrove. */
  protected popoverToggled(event: Event, state: 'confirm' | 'more'): void {
    const open = (event as ToggleEvent).newState === 'open';
    (state === 'confirm' ? this.confirmOpen : this.moreOpen).set(open);
    const popover = event.target as HTMLElement;
    if (!open && this.popoverTrigger && (!document.activeElement || document.activeElement === document.body
      || popover.contains(document.activeElement))) this.popoverTrigger.focus();
  }

  protected openConfirm(trigger: HTMLElement): void {
    const popover = this.confirmPopover()?.nativeElement;
    if (popover) this.openPopover(popover, trigger);
  }

  /** Conferma dal popover: chiude il popover solo se la conferma è andata a buon fine (la vista passa alla revisione pubblicata). */
  protected async confirmDraft(mode: 'Normal' | 'Discrepancy'): Promise<void> {
    await this.confirm(mode);
    const popover = this.confirmPopover()?.nativeElement;
    if (this.tab() !== 'draft') {
      if (popover?.matches(':popover-open')) popover.hidePopover();
      // The popover leaves with the draft view, possibly before its toggle event: the state must not stay «open».
      this.confirmOpen.set(false);
    }
  }

  protected attestLine(key: string): void {
    const line = this.lines().find(item => item.key === key);
    if (line) void this.attestAmount(line);
  }

  /** Esc on the action dialog: ignored while its operation runs, so the result is never lost (nit 5). */
  protected cancelAction(event: Event): void {
    if (this.busy()) event.preventDefault();
  }

  protected chooseAction(popover: HTMLElement, action: Action): void {
    popover.hidePopover();
    this.prepare(action);
  }

  /**
   * Scorciatoie della revisione, tutte con modificatore (WCAG 2.1.4) e attive anche dentro i campi: Alt+↓/↑ riga, Alt+Maiusc+↓/↑
   * riga da verificare, Alt+Invio dettaglio, Alt+F filtro, Ctrl+S salva, Esc chiude il dettaglio.
   */
  protected shortcut(event: KeyboardEvent): void {
    if (this.tab() !== 'draft' || !this.workspaceShown() || event.defaultPrevented) return;
    // Un dialogo modale di altri (navigazione, account, azione) ha la precedenza; i popover gestiscono da soli Esc.
    const modal = document.querySelector('dialog:modal');
    if (modal && !modal.classList.contains('review-photo')) return;
    const key = event.key;
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && key.toLowerCase() === 's') {
      // The browser's «Save page» is replaced only when there is something to save (nit 1).
      if (!this.canSave()) return;
      event.preventDefault();
      void this.save();
      return;
    }
    if (event.altKey && !event.ctrlKey && !event.metaKey) {
      if (key === 'ArrowDown' || key === 'ArrowUp') {
        // Only on the item list, and never inside a native control that uses Alt+arrows itself (select, date and time).
        const target = event.target as HTMLElement | null;
        if (this.reviewSection() !== 'items'
          || target?.closest('select, input:is([type=date], [type=time], [type=datetime-local], [type=month], [type=week])')) return;
        event.preventDefault();
        this.step(key === 'ArrowDown' ? 1 : -1, event.shiftKey);
      } else if (key === 'Enter' && !event.shiftKey) {
        const selected = this.selection()?.id;
        if (!selected || this.mobile()) return;
        event.preventDefault();
        this.selectReviewSection('items');
        this.toggleDetail(selected);
        this.linesPanel()?.reveal(selected, true);
      } else if (event.code === 'KeyF' && !event.shiftKey) {
        event.preventDefault();
        this.toggleFilter();
      }
      return;
    }
    if (key === 'Escape' && !event.altKey && !document.querySelector(':popover-open') && !modal) {
      const selected = this.selection()?.id;
      if (selected && this.expanded().has(selected) && this.reviewSection() === 'items') {
        event.preventDefault();
        this.toggleDetail(selected);
        this.linesPanel()?.reveal(selected, true);
      }
    }
  }

  protected isFlagged(line: EditorLine): boolean {
    const source = line.source;
    return !source || source.kind === 'Unknown' || !source.lineAmount || !(source.description || source.rawText)
      || this.amountSuspect(line) || !!this.review()?.issues.some(issue => issue.entityId === source.lineVersionId);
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
      const edits = this.editedDescriptions(draft.data);
      this.similar.set([]);
      const result = await this.client.mutate(undefined, draft.etag,
        headers => editReceiptDraft({ ...this.client.options(), headers, path, body }));
      this.draft.set(result);
      this.header.set(result.data.header);
      this.lines.set(result.data.lines.map(editableLine));
      this.review.set(null);
      this.attested.set(false);
      // Ricarica bozza, quadratura, anomalie ed estrazione: tutto lo stato mostrato viene dal server.
      await this.loadDraft(draft.data.draftId);
      this.notice.set(this.afterSave(draft.data, edits));
    }, error => explain(error, draftCodes));
  }

  /** Righe di cui l'utente ha cambiato la descrizione in questo salvataggio (sorgenti di una possibile propagazione). */
  private editedDescriptions(base: ReceiptDraftView): { key: string; description: string; occurrence: string | null }[] {
    const before = new Map(base.lines.map(line => [line.lineIdentityId, line.description ?? '']));
    return this.lines().filter(line => line.lineIdentityId && this.touched().has(line.key)
      && (line.description ?? '') !== (before.get(line.lineIdentityId) ?? ''))
      .map(line => ({ key: line.key, description: line.description ?? '', occurrence: lineExtras(line.source).occurrenceKey ?? null }));
  }

  /** Confronta le descrizioni prima/dopo il salvataggio: avvisa delle occorrenze aggiornate dal server e propone le altre. */
  private afterSave(base: ReceiptDraftView, edits: { key: string; description: string; occurrence: string | null }[]): string {
    if (!edits.length) return 'Bozza salvata.';
    const before = new Map(base.lines.map(line => [line.lineIdentityId, line.description ?? '']));
    const edited = new Set(edits.map(edit => edit.key));
    const updated = this.lines().filter(line => !edited.has(line.key) && before.has(line.key)
      && (line.description ?? '') !== (before.get(line.key) ?? ''));
    const updatedKeys = new Set(updated.map(line => line.key));
    const suggestions: SimilarSuggestion[] = [];
    for (const edit of edits.filter(item => item.occurrence)) {
      const keys = this.lines().filter(line => !edited.has(line.key) && !updatedKeys.has(line.key)
        && lineExtras(line.source).occurrenceKey === edit.occurrence && (line.description ?? '') !== edit.description
        && !suggestions.some(item => item.keys.includes(line.key))).map(line => line.key);
      if (keys.length) suggestions.push({ description: edit.description, keys });
    }
    this.similar.set(suggestions);
    return updated.length
      ? `Bozza salvata. Descrizione aggiornata su ${updated.length} ${updated.length === 1 ? 'occorrenza' : 'occorrenze'} dello stesso prodotto.`
      : 'Bozza salvata.';
  }

  /** Applica la descrizione alle righe simili solo nel modulo (non prezzi né quantità): il salvataggio resta all'utente. */
  protected applySimilar(index: number): void {
    const item = this.similar()[index];
    if (!item) return;
    this.touched.update(current => new Set([...current, ...item.keys]));
    this.lines.update(lines => lines.map(line => item.keys.includes(line.key) ? { ...line, description: item.description } : line));
    this.similar.update(current => current.filter((_, position) => position !== index));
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

  /**
   * Conferma del proprietario che l'importo di una riga «da verificare» è quello stampato per la voce (ADR-36, D2): non cambia
   * l'importo né nessun altro dato, la bozza avanza di versione. Stessa versione (If-Match) della bozza letta e chiave di
   * idempotenza stabile finché l'operazione non riesce. Lo stato della riga viene sempre riletto dal server: se il proprietario
   * ha cambiato l'importo la riga non è più «da verificare» e la conferma non serve (409). Se il server dice che lo stato
   * mostrato era vecchio, la bozza si rilegge prima del messaggio.
   */
  protected async attestAmount(line: EditorLine): Promise<void> {
    const draft = this.draft();
    const source = line.source;
    if (!draft || !source || this.resolutionLocked() || !this.canAttestAmount(line) || this.amountEdited(line)) return;
    await this.run(async () => {
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId, lineIdentityId: source.lineIdentityId };
      try {
        const { data } = await this.client.versioned(['amount-attestation', path, draft.etag], draft.etag,
          headers => attestReceiptLineAmount({ ...this.client.options(), headers, path }));
        await this.loadDraft(draft.data.draftId);
        this.notice.set(data?.changed === false ? 'L’importo era già confermato.' : 'Importo confermato: hai verificato che è quello stampato sulla foto.');
      } catch (error) {
        if (error instanceof RequestFailed && staleAttestationCodes.has(error.code)) {
          try { await this.loadDraft(draft.data.draftId); } catch { /* il messaggio resta valido */ }
        }
        throw error;
      }
    }, error => explain(error, attestationCodes));
  }

  protected acceptProduct(event: AcceptEvent): Promise<void> {
    return this.changeProduct(event);
  }

  protected unlinkProduct(lineIdentityId: string): Promise<void> {
    return this.changeProduct({ lineIdentityId, productId: null, formatId: null });
  }

  /**
   * Associa un punto vendita verificato alla bozza: solo l'intestazione cambia, con la versione (ETag) letta. I messaggi dei
   * codici del punto vendita vengono da `shared/problems` (422 `invalid_receipt_store`), salvo `store_chain_mismatch` che sulla
   * bozza ha il testo proprio di {@link draftCodes}.
   */
  protected async useStore(storeId: string): Promise<void> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return;
    await this.run(async () => {
      const header = { ...draft.data.header, storeId, declaredTotal: decimal(draft.data.header.declaredTotal) };
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      await this.client.mutate(undefined, draft.etag,
        headers => editReceiptDraft({ ...this.client.options(), headers, path, body: { header, lines: null } }));
      await this.loadDraft(draft.data.draftId);
      this.notice.set('Punto vendita associato alla bozza. Gli importi non cambiano.');
    }, error => explainProblem(error, { codes: draftCodes }));
  }

  /** Dopo l'associazione di un punto vendita a scontrini già pubblicati: si rilegge la revisione corrente e si torna al pannello. */
  protected async storeRelinked(count: number): Promise<void> {
    await this.run(async () => {
      await this.load('published');
      this.notice.set(count === 0 ? 'Nessuna modifica: gli scontrini erano già associati a questo punto vendita.' : count > 1
        ? `Punto vendita associato a ${count} scontrini con una nuova revisione ciascuno. Importi e totali non cambiano.`
        : 'Punto vendita associato con una nuova revisione. Importi e totali non cambiano.');
    });
    afterNextRender({ write: () => this.relinkPanel()?.reveal(false) }, { injector: this.injector });
  }

  /**
   * Collegamento diretto `?scontrino=<id>&sezione=punto-vendita`: con una bozza apre la scheda «Dati scontrino» sul pannello
   * del punto vendita, altrimenti apre la scelta del punto vendita della revisione pubblicata corrente. In entrambi i casi il
   * pannello riceve il focus. Restituisce `false` se nessuno dei due pannelli è disponibile (dati non ancora o non letti).
   */
  private openStoreSection(): boolean {
    const draft = this.draft()?.data;
    if (draft && draft.status !== 'Processing' && this.header()) {
      this.tab.set('draft');
      this.selectReviewSection('data');
      afterNextRender({ write: () => this.storePanel()?.reveal() }, { injector: this.injector });
      return true;
    }
    if (this.publication()?.isCurrent) {
      this.tab.set('published');
      afterNextRender({ write: () => this.relinkPanel()?.reveal(true) }, { injector: this.injector });
      return true;
    }
    return false;
  }

  protected async proposeLine(event: ProposeEvent): Promise<ProposeOutcome> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return { ok: false, message: 'Salva la bozza prima di proporre un prodotto.' };
    let outcome: ProposeOutcome = { ok: false, message: 'Operazione non riuscita. Puoi riprovare.' };
    await this.run(async () => {
      const body = { receiptId: this.receiptId(), draftId: draft.data.draftId, lineIdentityId: event.lineIdentityId,
        expectedDraftVersion: draft.data.draftVersion, suggestion: event.suggestion, includeEquivalent: true };
      try {
        // Stessa chiave di idempotenza finché il contenuto non cambia: un nuovo tentativo dopo un errore non duplica la proposta.
        await this.client.mutate(['from-line', body], undefined, headers => createProposalFromLine({ ...this.client.options(), headers, body }));
      } catch (error) {
        if (!(error instanceof RequestFailed)) throw error;
        outcome = { ok: false, message: this.proposalFailure(error) };
        if (error.status === 412 || error.code === 'draft_version_mismatch') {
          // La bozza è cambiata: si ricarica, il modulo conserva i dati inseriti.
          try { await this.loadDraft(draft.data.draftId); } catch { /* il messaggio resta valido */ }
        }
        return;
      }
      outcome = { ok: true };
      await this.loadDraft(draft.data.draftId);
      this.notice.set('Proposta creata in bozza e collegata alla riga. Per renderla disponibile al catalogo va inviata ai curatori.');
      this.proposalCreated.set(true);
    });
    return outcome;
  }

  private proposalFailure(error: RequestFailed): string {
    if (error.status === 403 || error.code === 'authorization_required') {
      return 'Per creare e inviare proposte serve l’autorizzazione al contributo «Catalogo». Concedila in Impostazioni › Condivisione contributi, poi riprova.';
    }
    if (error.status === 412 || error.code === 'draft_version_mismatch') {
      return 'La bozza era cambiata e l’ho ricaricata. I dati del modulo sono conservati: controllali e riprova.';
    }
    if (error.status === 409) {
      return 'La proposta è in conflitto con lo stato attuale (la riga è già collegata ad altro, oppure esiste una proposta diversa). Controlla la riga e riprova.';
    }
    if (error.status === 422) {
      return `Dati della proposta non validi. ${explainProblem(error)}`;
    }
    return explainProblem(error);
  }

  // Ricalcolo dei soli suggerimenti di riconoscimento (nessuna nuova estrazione), con il job seguito fino al termine.
  protected async recomputeSuggestions(): Promise<void> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return;
    await this.run(async () => {
      const path = { receiptId: this.receiptId(), draftId: draft.data.draftId };
      const { data } = await this.client.versioned(['recompute', path, draft.etag], draft.etag,
        headers => recomputeReceiptResolution({ ...this.client.options(), headers, path, body: { lineIdentityIds: null } }));
      // La 202 ha già incrementato la versione della bozza: il job è vincolato a quella; la UI resta bloccata (busy) finché non termina.
      this.notice.set('Ricalcolo dei suggerimenti in corso: la bozza resta bloccata fino al termine…');
      const jobId = data?.jobId ?? null;
      let status = jobId ? 'Queued' : 'Succeeded';
      for (let attempt = 0; jobId && !terminalJobs.has(status) && attempt < 90 && !this.destroy.destroyed; attempt++) {
        await new Promise(resolve => window.setTimeout(resolve, 1500));
        const job = await this.optional(this.client.read(readReceiptJob({ ...this.client.options(), path: { id: jobId } })));
        status = job?.data.status ?? 'Failed';
      }
      await this.loadDraft(draft.data.draftId);
      if (status === 'Succeeded') this.notice.set('Suggerimenti AI aggiornati.');
      else if (status === 'Cancelled') this.feedback.set('Il ricalcolo è stato annullato perché la bozza è cambiata nel frattempo. Puoi rilanciarlo.');
      else if (terminalJobs.has(status)) this.feedback.set('Il ricalcolo dei suggerimenti non è riuscito. Puoi riprovare.');
      else this.notice.set('Il ricalcolo richiede più tempo del previsto: aggiorna la pagina tra poco per vedere i nuovi suggerimenti.');
    });
  }

  // Invio della proposta in bozza ai curatori (il curatore passa poi alla pagina di revisione, che applica i controlli di sempre).
  protected async submitProposal(bundleId: string): Promise<void> {
    const draft = this.draft();
    if (!draft || this.resolutionLocked()) return;
    await this.run(async () => {
      const { data: bundles } = await this.client.read(listProposalBundles({ ...this.client.options(), query: { limit: 50 } }));
      const bundle = bundles.find(item => item.id === bundleId);
      if (!bundle) throw new RequestFailed(404);
      try {
        await this.client.mutate(['submit', bundle.id, bundle.version], undefined, headers => submitProposalBundle({
          ...this.client.options(), headers, path: { id: bundle.id }, body: { expectedVersion: bundle.version } }));
      } catch (error) {
        if (error instanceof RequestFailed && (error.status === 403 || error.code === 'authorization_required')) {
          this.feedback.set('Per inviare la proposta serve l’autorizzazione al contributo «Catalogo»: concedila in Impostazioni › Condivisione contributi.');
          return;
        }
        throw error;
      }
      await this.loadDraft(draft.data.draftId);
      this.notice.set(this.curator()
        ? 'Proposta inviata. Aprila nella revisione del catalogo per approvarla: i controlli restano quelli di sempre.'
        : 'Proposta inviata ai curatori.');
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
    this.preview.set(null);
    this.previewState.set('idle');
    // Il dialogo si apre (e riceve il fuoco sul titolo) dall'effetto collegato ad `action`.
    if (action === 'reprocess') void this.loadPreview();
  }

  /** Anteprima di sola lettura della configurazione che il reprocess userebbe (nessuna bozza né job creati). */
  protected async loadPreview(): Promise<void> {
    this.previewState.set('loading');
    try {
      const { data } = await this.client.read(previewReceiptReprocess({ ...this.client.options(), path: { receiptId: this.receiptId() } }));
      if (this.action() !== 'reprocess') return;
      this.preview.set(data);
      this.previewState.set('idle');
    } catch {
      if (this.action() === 'reprocess') this.previewState.set('error');
    }
  }

  /** «Riprova l'estrazione» dallo stato di fallimento: stesso dialogo (motivo e anteprima) della rielaborazione. */
  protected retryExtraction(): void { this.prepare('reprocess'); }

  /** «Inserisci le righe a mano»: passa alla modifica ordinaria con una riga vuota pronta. */
  protected enterManually(): void {
    this.manualEntry.set(true);
    this.selectReviewSection('items');
    this.addLine();
  }

  protected async applyAction(): Promise<void> {
    const action = this.action();
    const document = this.document();
    const draft = this.draft();
    const reason = this.actionReason().trim();
    if (!action || !document || !reason || this.dirty() || (action === 'reprocess' && this.preview()?.available === false)) return;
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
    this.expanded.set(new Set());
    this.hoverLine.set(null);
    this.attested.set(false);
    this.discrepancyReason.set('');
    this.duplicateDecision.set('KeepBoth');
    this.duplicateReason.set('');
    this.action.set(null);
    this.actionReason.set('');
    this.manualEntry.set(false);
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

  private async run(work: () => Promise<void>, describe: (error: unknown) => string = explain): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    this.proposalCreated.set(false);
    try { await work(); }
    catch (error) {
      if (error instanceof RequestFailed && error.status === 412) this.needsReload.set(true);
      this.feedback.set(describe(error));
    } finally { this.busy.set(false); }
  }
}
