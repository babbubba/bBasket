import { RequestFailed } from './api-client';

/**
 * Unico catalogo dei messaggi italiani per codice problem e per stato HTTP. Le pagine non hanno tabelle proprie: per un testo
 * più preciso nel loro contesto passano a {@link explainProblem} un {@link ProblemContext} con override espliciti.
 */
const byCode: Record<string, string> = {
  // Scontrini, bozze e immagini.
  invalid_receipt_decimal: 'Controlla quantità e importi. Il totale ammette due cifre decimali.',
  invalid_receipt_header: 'Controlla l’intestazione: la valuta va indicata con 3 lettere (per esempio EUR) e il fuso orario deve essere valido.',
  confirmation_requires_review: 'La bozza richiede una verifica prima della conferma.',
  extraction_required: 'Serve un’estrazione dalle immagini per ricalcolare i suggerimenti.',
  recompute_in_progress: 'Un ricalcolo dei suggerimenti è già in corso. Attendi il termine.',
  invalid_page_manifest: 'Le pagine caricate sono cambiate. Controlla l’ordine delle immagini.',
  // Conferma dell'importo di una riga (ADR-36).
  amount_attestation_not_required: 'L’importo di questa riga non richiede più conferma: è già verificato oppure è stato modificato.',
  amount_required: 'La riga non ha un importo da confermare: inserisci l’importo stampato sulla foto e salva la bozza.',
  // Catalogo.
  invalid_gtin: 'Il GTIN non è valido: controlla le cifre e la cifra di controllo.',
  category_cycle: 'Lo spostamento creerebbe un ciclo nella tassonomia.',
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
  unknown_receipt_line: 'La riga non esiste più. Ricarica lo scontrino.',
  forbidden: 'Non hai i permessi per questa operazione.',
  basis_required: 'Aggiungi almeno una colonna (per 100 g, per 100 ml o per porzione).',
  values_required: 'Inserisci almeno un valore nutrizionale in ogni colonna.',
  nutrition_required: 'Inserisci almeno un valore nutrizionale prima di inviare.',
  bound_required: 'Indica il limite per «meno di» (per esempio 0,5).',
  bound_not_allowed: 'Il limite si indica solo con «meno di».',
  value_not_allowed: 'Tracce e «non indicato» non hanno un numero.',
  value_required: 'Indica il valore, oppure scegli «tracce» o «non indicato».',
  negative_value: 'I valori non possono essere negativi.',
  value_out_of_range: 'Un valore è fuori dai limiti consentiti.',
  value_precision: 'Un valore ha troppe cifre decimali.',
  invalid_value: 'Un valore non è valido.',
  invalid_qualifier: 'Qualificatore non valido.',
  unknown_nutrient: 'Nutriente non riconosciuto.',
  duplicate_nutrient: 'Un nutriente compare due volte nella stessa colonna.',
  duplicate_basis: 'Due colonne hanno la stessa base.',
  invalid_basis: 'Una colonna non è valida.',
  invalid_basis_kind: 'Tipo di colonna non valido.',
  invalid_basis_quantity: 'Indica insieme quantità e unità della porzione, oppure lascia entrambe vuote.',
  invalid_basis_unit: 'La porzione si esprime in g o ml.',
  too_many_bases: 'Troppe colonne.',
  too_many_values: 'Troppi valori nella tabella.',
  unit_required: 'Manca l’unità di un valore.',
  capture_not_editable: 'Questa tabella non è più modificabile.',
  product_unresolved: 'Il prodotto è ancora in proposta: potrai inviare i valori dopo la sua approvazione.',
  product_or_proposal_required: 'Scegli il prodotto.',
  format_requires_product: 'Scegli prima il prodotto.',
  format_product_mismatch: 'Il formato scelto non appartiene a questo prodotto.',
  validity_before_current: 'La data di validità è precedente alla versione già approvata.',
  nutrition_not_found: 'Tabella non disponibile.',
  invalid_receipt_store: 'Il punto vendita scelto non esiste o non è utilizzabile: il punto vendita e la sua insegna devono essere verificati. Aggiorna l’elenco e riprova.',
  store_chain_mismatch: 'Il punto vendita appartiene a un’altra insegna.',
  retailer_match_ambiguous: 'Nel catalogo esistono già record che potrebbero corrispondere: scegli quale riusare.',
  retail_chain_alias_match: 'Il nome proposto coincide solo con l’alias di un’insegna esistente: scegli esplicitamente se riusarla.',
  store_address_conflict: 'Esiste già un punto vendita allo stesso indirizzo senza codice: scegli se riusarlo.',
  legal_entity_country_mismatch: 'La società scelta è di un altro paese rispetto al punto vendita: scegline una dello stesso paese o toglila.',
  // Amministrazione AI: impostazioni dei provider (ADR-34) e policy sui dati di OpenRouter (ADR-35).
  invalid_settings: 'Impostazioni non valide. Ricarica la pagina e riprova.',
  invalid_url: 'URL non valido.',
  url_too_long: 'URL troppo lungo.',
  url_scheme_not_allowed: 'Schema non consentito: OpenRouter richiede https.',
  url_credentials_not_allowed: 'L’URL non deve contenere utente o password.',
  url_query_not_allowed: 'L’URL non deve contenere parametri o frammenti.',
  url_path_invalid: 'Percorso non valido (llama.cpp usa il percorso /v1).',
  url_host_not_allowed: 'Host non consentito dalla configurazione del deploy.',
  invalid_api_key: 'Chiave non valida: niente spazi o caratteri di controllo.',
  api_key_required: 'L’URL punta a un host diverso: la chiave corrente non viene trasferita. Inserisci una nuova chiave oppure scegli “Rimuovi”.',
  data_mode_ack_required: 'Per passare alla modalità permissiva conferma di aver letto le conseguenze.',
  data_mode_not_supported: 'La policy sui dati è prevista solo per OpenRouter.',
  provider_not_applicable: 'Questo provider non è applicabile nella modalità del deploy.',
  // Prezzi, spesa e diagnostica delle fonti (X4).
  invalid_price_filter: 'Filtro dei prezzi non valido. Aggiorna la pagina e riprova.',
  invalid_period: 'Il periodo non è valido: la data iniziale deve precedere quella finale.',
  invalid_currency: 'Valuta non valida: usa un codice di tre lettere (es. EUR).',
  invalid_filter: 'Un filtro non è valido.',
  invalid_status: 'Lo stato scelto non è valido.',
  invalid_reason: 'Il motivo scelto non è valido.',
  invalid_limit: 'Numero di risultati per pagina non valido.',
  invalid_cursor: 'La pagina richiesta non è più valida: ricarica l’elenco.',
  invalid_price_cursor: 'La pagina richiesta non è più valida: ricarica l’elenco dei prezzi.',
  invalid_store_filter: 'Combinazione di filtri sul punto vendita non valida.',
  invalid_printed_group: 'Il gruppo del punto vendita stampato non è più valido: ricarica il riepilogo delle spese.',
  invalid_receipt_selection: 'Selezione di scontrini non valida: da 1 a 100 scontrini.',
  invalid_body: 'Richiesta non valida: aggiorna la pagina e riprova.',
  payload_too_large: 'La richiesta è troppo grande: riduci il testo o la selezione e riprova.',
  market_scope_required: 'Scegli un prodotto prima di cercare i prezzi del mercato.',
  retail_chain_exists: 'Esiste già un’insegna con questo nome o alias.',
  legal_entity_exists: 'Esiste già una società con questi dati.',
  store_already_exists: 'Esiste già un punto vendita con lo stesso codice o indirizzo.',
  retail_chain_alias_in_use: 'Questo alias è già usato da un’altra insegna.',
  store_requires_code_or_address: 'Indica almeno il codice del punto vendita o l’indirizzo.',
  invalid_time_zone: 'Il fuso orario non è valido.',
  unknown_legal_entity: 'La società scelta non esiste.',
  unknown_retail_chain: 'Scegli l’insegna.',
  if_match_required: 'Versione mancante: ricarica e riprova.',
  invalid_if_match: 'Versione non valida: ricarica e riprova.',
  invalid_evidence: 'Il riferimento allo scontrino non è valido.',
};
const byStatus: Record<number, string> = {
  0: 'Connessione interrotta. Puoi riprovare.',
  401: 'Sessione scaduta. Accedi di nuovo.',
  403: 'Non hai i permessi per questa operazione.',
  404: 'Elemento non disponibile.',
  409: 'Operazione in conflitto con lo stato corrente. Ricarica e riprova.',
  412: 'Le informazioni sono cambiate nel frattempo. Ricarica e riprova.',
  413: 'La richiesta è troppo grande. Riduci la selezione e riprova.',
  415: 'Formato della richiesta non supportato.',
  422: 'Controlla i dati inseriti e riprova.',
  428: 'Versione mancante: ricarica e riprova.',
  // Il limitatore di frequenza risponde senza corpo: si riconosce solo dallo stato.
  429: 'Troppe richieste, riprova tra un minuto.',
  503: 'Servizio temporaneamente non disponibile. Puoi riprovare.',
};

const fallback = 'Operazione non riuscita. Puoi riprovare.';

/**
 * Override di un contesto (pagina o operazione). Ordine: codice del contesto, codice comune, stato del contesto, stato comune.
 * Uno stato del contesto non copre quindi un codice noto: serve solo quando il server non dà un codice riconosciuto.
 */
export interface ProblemContext {
  readonly codes?: Readonly<Record<string, string>>;
  readonly statuses?: Readonly<Record<number, string>>;
}

export function explainProblem(error: unknown, context: ProblemContext = {}): string {
  if (!(error instanceof RequestFailed)) return fallback;
  return context.codes?.[error.code] ?? byCode[error.code] ?? context.statuses?.[error.status] ?? byStatus[error.status] ?? fallback;
}

export const bundleStatus: Record<string, string> = {
  Draft: 'Bozza', Submitted: 'In revisione', Approved: 'Approvata', Rejected: 'Rifiutata', Conflicting: 'In conflitto',
  Withdrawn: 'Ritirata',
};

export const itemTypes: Record<string, string> = {
  Brand: 'Marca', MerchandiseProduct: 'Famiglia di prodotto', CommercialProduct: 'Prodotto', ProductFormat: 'Formato',
  ProductIdentifier: 'GTIN', GlobalReceiptAlias: 'Alias scontrino', NutritionProfile: 'Valori nutrizionali',
  RetailChain: 'Insegna', RetailerLegalEntity: 'Società', Store: 'Punto vendita',
};
