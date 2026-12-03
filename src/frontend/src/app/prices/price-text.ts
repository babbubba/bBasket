import { RequestFailed } from '../receipts/receipt-client';
import { explainProblem } from '../shared/problems';

/** Testi italiani dei codici restituiti dalle API dei prezzi: nessuna logica, solo etichette. */

/** Condizioni dei prezzi di mercato. */
export const promotionLabels: Record<string, string> = {
  Regular: 'Prezzo ordinario',
  GeneralPromotion: 'Promozione generale',
  Personal: 'Prezzo ordinario, sconto personale escluso',
};

/** Condizioni dei propri acquisti: accetta i valori attuali (Discounted/None) e la classificazione Regular/GeneralPromotion/Personal/Unknown. */
export const personalPromotionLabels: Record<string, string> = {
  Regular: 'Nessuna promozione',
  None: 'Nessuna promozione',
  GeneralPromotion: 'In promozione',
  Discounted: 'In promozione',
  Personal: 'Sconto personale',
  Unknown: 'Promozione non nota',
};

export const quantityOriginLabels: Record<string, string> = {
  Unknown: 'Origine della quantità non registrata',
  Printed: 'Quantità stampata sullo scontrino',
  Derived: 'Quantità ricavata dagli importi',
  Manual: 'Quantità inserita da te',
  AiProposal: 'Quantità proposta dall’analisi automatica',
  VerifiedAlias: 'Quantità da alias verificato',
};

export const comparableReasonLabels: Record<string, string> = {
  NotAProductLine: 'Non è una riga di prodotto: nessun prezzo confrontabile.',
  IdentityUnresolved: 'Prodotto non identificato: il prezzo non viene confrontato con altri acquisti.',
  NoNormalizedPrice: 'Quantità o unità non documentate: nessun prezzo al kg o al litro.',
  QuantityUnknown: 'Quantità non documentata: nessun prezzo al kg, al litro o al pezzo.',
};

export const sourceStatusLabels: Record<string, string> = {
  Published: 'Condiviso',
  PendingIdentity: 'Identità da completare',
  PendingAuthorization: 'Condivisione non autorizzata',
  PendingReview: 'Dati da correggere',
  Ineligible: 'Non idoneo',
  Withdrawn: 'Ritirato',
};

export const sourceStatusTones: Record<string, 'neutral' | 'success' | 'warning' | 'error' | 'info'> = {
  Published: 'success', PendingIdentity: 'warning', PendingAuthorization: 'info', PendingReview: 'warning',
  Ineligible: 'neutral', Withdrawn: 'neutral',
};

export const sourceReasonLabels: Record<string, string> = {
  VerifiedIdentityRequired: 'Mancano il prodotto o il punto vendita verificati.',
  IdentitySuspended: 'Un’identità collegata (prodotto, punto vendita o formato) non è più verificata.',
  CurrencyUnknown: 'La valuta dello scontrino non è valida.',
  QuantityUncertain: 'La quantità acquistata non è documentata o non è certa.',
  SaleUnitUnknown: 'L’unità di vendita non è riconosciuta.',
  PriceUnknown: 'L’importo netto della riga non è noto.',
  AttributionUnknown: 'Non è chiaro se lo sconto è incluso nel prezzo della riga.',
  PersonalDiscountNotSeparable: 'Sconto personale non separabile: il prezzo non rappresenta lo scaffale.',
  FormatUnitUnknown: 'L’unità del formato di catalogo non è riconosciuta.',
  NormalizationUnknown: 'Non è possibile calcolare un prezzo confrontabile (al kg, al litro o al pezzo).',
  PriceOutsidePrecision: 'Il prezzo calcolato è fuori dai limiti consentiti.',
  PriceOptInRequired: 'La condivisione dei prezzi non è autorizzata: il prezzo resta solo tuo.',
  ReceiptDiscrepancy: 'Lo scontrino ha una discrepanza tra totale dichiarato e calcolato.',
  NotAProductLine: 'La riga non è un prodotto (per esempio sconto, reso o servizio).',
  ReceiptVoided: 'Lo scontrino è stato annullato.',
  ReceiptRevisionSuperseded: 'Lo scontrino è stato rettificato: la riga è stata rivalutata nella nuova revisione.',
  Evaluating: 'La valutazione non è ancora completata.',
  Eligible: 'Il prezzo è idoneo e condiviso.',
};

export function sourceReasonLabel(reason: string | null | undefined, status?: string): string {
  if (!reason) return status === 'Published' ? sourceReasonLabels['Eligible'] ?? '' : 'Motivo non indicato.';
  return sourceReasonLabels[reason] ?? 'Motivo non riconosciuto dalla pagina (' + reason + ').';
}

/** Azione corretta suggerita dal server: l'interfaccia la traduce in un link o in un pulsante, il server non la esegue mai. */
export interface LinkAction { kind: 'link'; label: string; fragment?: string; route: string[]; query?: Record<string, string> }
export type SourceAction = LinkAction | { kind: 'reevaluate'; label: string } | { kind: 'info'; label: string };

/** Collegamento allo scontrino; `store` apre direttamente il pannello del punto vendita. */
export function receiptLink(receiptId: string, store = false): Record<string, string> {
  return store ? { scontrino: receiptId, sezione: 'punto-vendita' } : { scontrino: receiptId };
}

const receiptActions: Record<string, string> = {
  ProposeOrLinkProduct: 'Collega o proponi il prodotto nello scontrino',
  AssociateStore: 'Associa il punto vendita nello scontrino',
  CorrectQuantity: 'Correggi quantità e unità nello scontrino',
  CorrectPrice: 'Correggi l’importo nello scontrino',
  ReviewReceipt: 'Controlla lo scontrino',
};

export function sourceAction(code: string, receiptId: string): SourceAction | null {
  const label = receiptActions[code];
  if (label) return { kind: 'link', label, route: ['/'], query: receiptLink(receiptId, code === 'AssociateStore') };
  switch (code) {
    case 'EnableSharing': return { kind: 'link', label: 'Valuta la condivisione nelle impostazioni', route: ['/impostazioni'], fragment: 's-Price' };
    case 'WaitForCuratorReview': return { kind: 'info', label: 'In attesa della revisione di un curatore: nessuna azione richiesta.' };
    case 'Reevaluate': return { kind: 'reevaluate', label: 'Ricontrolla questa fonte' };
    default: return null;
  }
}

/**
 * Testi degli errori delle API dei prezzi. TODO(F1): spostarli in `byCode` di `shared/problems.ts` (stesse chiavi e testi),
 * poi rimuovere questa tabella e `explainPriceProblem` a favore di `explainProblem`.
 */
export const priceErrors: Record<string, string> = {
  invalid_price_filter: 'Filtro non valido. Aggiorna la pagina e riprova.',
  invalid_period: 'Il periodo non è valido.',
  invalid_currency: 'La valuta non è valida.',
  invalid_filter: 'Un filtro non è valido.',
  invalid_status: 'Lo stato scelto non è valido.',
  invalid_reason: 'Il motivo scelto non è valido.',
  invalid_limit: 'Il numero di risultati richiesto non è valido.',
  invalid_cursor: 'La pagina richiesta non è più valida. Ricarica l’elenco.',
  invalid_store_filter: 'Questi filtri non possono essere combinati.',
  invalid_receipt_selection: 'La selezione degli scontrini non è valida.',
  market_scope_required: 'Scegli un prodotto prima di cercare i prezzi del mercato.',
};

/** Spiega un errore delle API dei prezzi; per i codici non propri della pagina usa le spiegazioni condivise. */
export function explainPriceProblem(error: unknown): string {
  if (error instanceof RequestFailed && priceErrors[error.code]) return priceErrors[error.code] ?? '';
  return explainProblem(error);
}
