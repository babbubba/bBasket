import type {
  PersonalPriceIdentity, PersonalPriceMatch, PersonalPriceNotComparable, PricePromotion, PriceSeriesBasis,
} from '../api/generated/types.gen';
import { receiptLink } from '../shared/receipt-link';

/** Testi italiani dei codici restituiti dalle API dei prezzi: nessuna logica, solo etichette. */

/** Condizioni dei prezzi di mercato: `Personal` è il prezzo di scaffale pagato con uno sconto personale, escluso dal dato. */
export const promotionLabels: Record<PricePromotion, string> = {
  Regular: 'Prezzo ordinario',
  GeneralPromotion: 'Promozione generale',
  Personal: 'Prezzo ordinario, sconto personale escluso',
  Unknown: 'Promozione non nota',
};

/** Condizioni dei propri acquisti. */
export const personalPromotionLabels: Record<PricePromotion, string> = {
  Regular: 'Nessuna promozione',
  GeneralPromotion: 'In promozione',
  Personal: 'Sconto personale',
  Unknown: 'Promozione non nota',
};

/** Filtro promozione dei propri acquisti (`promo=yes|no|unknown`). */
export const personalPromotionFilters = {
  yes: 'Con promozione o sconto personale',
  no: 'Senza promozione',
  unknown: 'Promozione non nota',
} as const;

export const identityLabels: Record<PersonalPriceIdentity, string> = {
  Verified: 'Identificato',
  Unresolved: 'Non identificato (testo stampato)',
};

export const matchLabels: Record<PersonalPriceMatch, string> = {
  ProductName: 'Trovato nel nome del prodotto verificato',
  PrintedText: 'Trovato nel testo stampato: il prodotto non è identificato',
};

/** Basi di confronto, nell'ordine dei filtri. */
export const basisLabels: Record<PriceSeriesBasis, string> = {
  NetMass: 'Per kg netto',
  DrainedMass: 'Per kg sgocciolato',
  Volume: 'Per litro',
  Item: 'Per pezzo',
  Pack: 'Per confezione',
};
export const bases = Object.keys(basisLabels) as PriceSeriesBasis[];

export const quantityOriginLabels: Record<string, string> = {
  Unknown: 'Origine della quantità non registrata',
  Printed: 'Quantità stampata sullo scontrino',
  Derived: 'Quantità ricavata dagli importi',
  Manual: 'Quantità inserita da te',
  AiProposal: 'Quantità proposta dall’analisi automatica',
  VerifiedAlias: 'Quantità da alias verificato',
};

export const comparableReasonLabels: Record<PersonalPriceNotComparable, string> = {
  NotAProductLine: 'Non è una riga di prodotto: nessun prezzo confrontabile.',
  IdentityUnresolved: 'Prodotto non identificato: il prezzo non viene confrontato con altri acquisti.',
  QuantityUnknown: 'Quantità non documentata: nessun prezzo al kg, al litro o al pezzo; resta il netto della riga.',
  NoNormalizedPrice: 'Unità o formato non utilizzabili: nessun prezzo al kg o al litro confrontabile.',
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
  AmountAssociationUnverified: 'Importo da verificare: apri lo scontrino e conferma o correggi l’importo della riga.',
  AutomaticPublicationSuspended: 'Condivisione automatica dei prezzi sospesa: rettifica lo scontrino e conferma l’importo della riga dopo averlo confrontato con la foto.',
  DiscountPublicationSuspended: 'Riga con sconto: mentre la condivisione automatica dei prezzi è sospesa il prezzo resta privato, perché lo sconto è letto dalla foto e non si può confermare.',
  AdjustmentPublicationSuspended: 'Il prezzo della riga non coincide con l’importo inserito o confermato (per esempio per un arrotondamento letto dalla foto): mentre la condivisione automatica dei prezzi è sospesa resta privato.',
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
  MarketDerivationPending: 'La fonte va ricontrollata con le regole attuali del mercato.',
  Eligible: 'Il prezzo è idoneo e condiviso.',
};

export function sourceReasonLabel(reason: string | null | undefined, status?: string): string {
  if (!reason) return status === 'Published' ? sourceReasonLabels['Eligible'] ?? '' : 'Motivo non indicato.';
  return sourceReasonLabels[reason] ?? 'Motivo non riconosciuto dalla pagina (' + reason + ').';
}

/** Azione corretta suggerita dal server: l'interfaccia la traduce in un link o in un pulsante, il server non la esegue mai. */
export interface LinkAction { kind: 'link'; label: string; fragment?: string; route: string[]; query?: Record<string, string> }
export type SourceAction = LinkAction | { kind: 'reevaluate'; label: string } | { kind: 'info'; label: string };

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
