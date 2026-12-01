import { RequestFailed } from '../receipts/receipt-client';

const byCode: Record<string, string> = {
  authorization_required: 'Per inviare questa proposta serve la tua autorizzazione. Concedila in Impostazioni › Condivisione contributi.',
  authorization_revoked: 'L’autorizzazione del proprietario è stata revocata: la proposta non può essere approvata.',
  authorization_decision_required: 'Indica se autorizzare o revocare.',
  stale_version: 'Le informazioni sono cambiate nel frattempo. Ricarica e riprova.',
  stale_global_version: 'Il record del catalogo è cambiato nel frattempo. Ricarica e riprova.',
  stale_revision: 'Lo scontrino è stato modificato dopo l’anteprima. Aggiorna l’anteprima e riprova.',
  draft_version_mismatch: 'La bozza è cambiata. Ricarica lo scontrino e riprova.',
  draft_not_editable: 'La bozza non è più modificabile.',
  working_draft_open: 'Lo scontrino ha una bozza aperta: confermala o annullala prima di aggiornarlo.',
  bundle_not_draft: 'La proposta non è più in bozza.',
  bundle_not_submitted: 'La proposta non è in attesa di revisione.',
  bundle_decided: 'La proposta è già stata decisa.',
  bundle_not_approved: 'Solo una proposta approvata può aggiornare gli scontrini passati.',
  duplicate_proposal: 'Esiste già una proposta identica.',
  duplicate_proposal_key: 'Due voci della proposta usano la stessa chiave.',
  proposal_items_required: 'Aggiungi almeno una voce alla proposta.',
  too_many_proposal_items: 'La proposta contiene troppe voci.',
  generic_alias_text: 'Il testo dell’alias è troppo generico per essere condiviso.',
  idempotency_conflict: 'Questa operazione risulta già eseguita con dati diversi. Ricarica la pagina.',
  idempotency_in_progress: 'Operazione ancora in corso. Attendi un momento e riprova.',
  invalid_idempotency_key: 'Operazione non valida. Ricarica la pagina e riprova.',
  reference_required: 'Manca un riferimento obbligatorio (per esempio il prodotto del formato).',
  unknown_catalog_reference: 'Un riferimento al catalogo non esiste.',
  reference_not_verified: 'Un riferimento al catalogo non è ancora verificato.',
  unknown_retail_chain: 'Scegli l’insegna dell’alias.',
  unknown_category: 'La categoria scelta non esiste.',
  unknown_product: 'Il prodotto scelto non esiste.',
  invalid_quantity: 'Indica almeno una quantità valida per il formato.',
  invalid_unit: 'Unità non valida: usa lettere minuscole (g, kg, ml, l, pz).',
  invalid_catalog_text: 'Controlla i nomi inseriti: sono vuoti o troppo lunghi.',
  invalid_payload_field: 'Un campo non è ammesso per questo tipo di voce.',
  mapping_conflict: 'Il riuso scelto non è coerente con la proposta.',
  catalog_conflict: 'Esiste già un record uguale nel catalogo.',
  product_not_mergeable: 'Il prodotto non è verificato e non può essere unito.',
  merge_into_self: 'Un prodotto non può essere unito a se stesso.',
  expected_version_required: 'Versione mancante: ricarica il prodotto e riprova.',
  line_not_relinkable: 'Questa riga non può essere aggiornata.',
  invalid_relink_selection: 'La selezione delle righe non è valida. Aggiorna l’anteprima.',
  proposal_not_linkable: 'Questa proposta non può essere collegata alla riga.',
  invalid_line_link: 'La riga non può essere collegata.',
  receipt_voided: 'Lo scontrino è stato annullato.',
  published_revision_required: 'Lo scontrino non ha una revisione pubblicata.',
  invalid_product_link: 'Il prodotto o il formato scelto non è verificato.',
  invalid_resolution: 'Scelta non valida.',
  record_state_changed: 'Il record è cambiato nel frattempo. Ricarica e riprova.',
  unknown_receipt_line: 'La riga non esiste più.',
  forbidden: 'Non hai i permessi per questa operazione.',
};
const byStatus: Record<number, string> = {
  0: 'Connessione interrotta. Puoi riprovare.',
  401: 'Sessione scaduta. Accedi di nuovo.',
  403: 'Non hai i permessi per questa operazione.',
  404: 'Elemento non disponibile.',
  409: 'Operazione in conflitto con lo stato corrente. Ricarica e riprova.',
  412: 'Le informazioni sono cambiate nel frattempo. Ricarica e riprova.',
  422: 'Controlla i dati inseriti e riprova.',
  503: 'Servizio temporaneamente non disponibile. Puoi riprovare.',
};

export function explainProblem(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  return byCode[error.code] ?? byStatus[error.status] ?? 'Operazione non riuscita. Puoi riprovare.';
}

export const bundleStatus: Record<string, string> = {
  Draft: 'Bozza', Submitted: 'In revisione', Approved: 'Approvata', Rejected: 'Rifiutata', Conflicting: 'In conflitto',
  Withdrawn: 'Ritirata',
};

export const itemTypes: Record<string, string> = {
  Brand: 'Marca', MerchandiseProduct: 'Famiglia di prodotto', CommercialProduct: 'Prodotto', ProductFormat: 'Formato',
  ProductIdentifier: 'GTIN', GlobalReceiptAlias: 'Alias scontrino',
};
