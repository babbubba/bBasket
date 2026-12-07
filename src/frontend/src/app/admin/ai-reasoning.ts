import type { ModelDto, ReasoningCapabilityDto, ReasoningRequest } from '../api/generated/types.gen';
import { RequestFailed } from '../shared/api-client';
import { toNumber } from './ai-format';

export type ReasoningMode = 'Off' | 'Effort' | 'Budget' | 'ModelDefault';

export const MODE_LABEL: Record<ReasoningMode, string> = {
  Off: 'Disattivato (default bBasket)', Effort: 'Effort', Budget: 'Budget di token', ModelDefault: 'Default del modello',
};

/** Limiti del contratto (server): budget di generazione 256..32768; budget reasoning almeno 256 e, in coda, 256 token per la risposta. */
export const MIN_TOKENS = 256;
export const MAX_OUTPUT = 32768;

/** Etichette italiane del codice di reasoning registrato nella selezione e nel ledger. */
export function reasoningCodeLabel(code: string | null | undefined): string {
  if (!code) return 'non registrato';
  if (code === 'off') return 'Disattivato';
  if (code === 'model-default') return 'Default del modello';
  if (code === 'legacy-unset') return 'Non specificato (revisione precedente)';
  if (code === 'sparky-deploy') return 'Impostazione del deploy (Sparky)';
  if (code.startsWith('effort:')) return `Effort: ${code.slice(7)}`;
  if (code.startsWith('budget:')) return `Budget: ${code.slice(7)} token`;
  return code;
}

const WARNING: Record<string, string> = {
  reasoning_default_on: 'Ragiona di default: senza impostazione esplicita può consumare tutto il budget.',
  reasoning_mandatory_off_incompatible: 'Il reasoning è obbligatorio nel modello: non si può disattivare, quindi con budget bassi la risposta può restare vuota.',
  max_completion_below_contract_budget: 'Il limite di output del modello è inferiore al budget di generazione del contratto: la risposta può essere troncata.',
  structured_outputs_unsupported: 'Non dichiara l’output strutturato (JSON schema): le chiamate possono essere rifiutate.',
};
export function warningLabel(code: string): string { return WARNING[code] ?? `Avviso: ${code}`; }

const VERIFY_WARNING: Record<string, string> = {
  reasoning_tokens_despite_off: 'Il modello ha consumato token di reasoning anche con il reasoning disattivato.',
  reasoning_over_half_of_output: 'Oltre metà dei token di output è reasoning.',
  headroom_low: 'Margine di output sotto il 25%: con scontrini lunghi la risposta può essere troncata.',
  budget_exhausted: 'Il budget di generazione si è esaurito (finish reason: length).',
};
export function verifyWarningLabel(code: string): string { return VERIFY_WARNING[code] ?? `Avviso: ${code}`; }

const CHECK: Record<string, string> = {
  provider_accepted_request: 'Richiesta accettata dal provider', finish_stop: 'Risposta completa (finish reason: stop)',
  schema_valid: 'Risposta conforme allo schema', items_found: 'Righe d’acquisto trovate (informativo)',
  valid_json: 'JSON valido', schema_honoured: 'Schema rispettato', image_understood: 'Immagine compresa', instruction_followed: 'Istruzione seguita',
};
export function checkLabel(name: string): string { return CHECK[name] ?? name; }

const FAILURE: Record<string, string> = {
  InvalidInput: 'Input non valido.', Unavailable: 'Servizio non disponibile.', Timeout: 'Tempo scaduto.', Cancelled: 'Operazione annullata.',
  ContextLimit: 'Contesto del modello superato.', InvalidSchema: 'Schema non valido.', MalformedOutput: 'Risposta non interpretabile.',
  UnsupportedCapability: 'Il modello non soddisfa il contratto (capacità non supportata o risposta non conforme).',
  RateLimited: 'Il servizio ha limitato le richieste.', BudgetExceeded: 'Budget mensile esaurito.',
  Truncated: 'Risposta troncata: budget di generazione insufficiente.', ProviderFailure: 'Errore del provider.',
  InvalidOutputReference: 'La risposta cita riferimenti non validi.',
  NoCompliantEndpoint: 'Nessun endpoint del modello rispetta la policy dati: in modalità protetta servono endpoint a conservazione zero (ZDR).',
  ReasoningBudgetExhausted: 'Il budget si è esaurito mentre il modello ragionava: nessuna risposta utile. Aumenta il budget di generazione o disattiva il reasoning.',
};
export function failureLabel(code: string | null | undefined): string { return code ? FAILURE[code] ?? code : ''; }

/** Messaggi dei codici di salvataggio e verifica introdotti con il budget di reasoning. Mai un valore scartato in silenzio. */
const SAVE_CODES: Record<string, string> = {
  reasoning_invalid: 'Impostazione di reasoning non valida: controlla modalità, effort e budget.',
  reasoning_budget_out_of_range: `Il budget di reasoning deve essere almeno ${MIN_TOKENS} token e non oltre il budget di generazione.`,
  reasoning_budget_leaves_no_output_room: `Il budget di reasoning lascia meno di ${MIN_TOKENS} token alla risposta: riducilo o aumenta il budget di generazione.`,
  max_output_tokens_out_of_range: `Il budget di generazione deve essere tra ${MIN_TOKENS} e ${MAX_OUTPUT.toLocaleString('it-IT')} token.`,
  reasoning_not_supported: 'Questo provider o modello non supporta il reasoning: resta disponibile solo «Disattivato».',
  reasoning_off_unsupported: 'Il modello ragiona sempre: non si può disattivare. Scegli Effort, Budget o Default del modello.',
  reasoning_effort_unsupported: 'Il livello di effort scelto non è supportato dal modello.',
  reasoning_budget_unsupported: 'Il modello non supporta un budget di token di reasoning: scegli Effort o Default del modello.',
  max_output_tokens_not_supported: 'I provider locali usano il budget di generazione predefinito del contratto: lascia il campo vuoto.',
  max_output_tokens_above_model_limit: 'Il budget di generazione supera il limite di output del modello.',
  verification_specialist_unsupported: 'La verifica del contratto è disponibile solo per ReceiptExtractor.',
  verification_provider_unsupported: 'La verifica del contratto è disponibile solo per i modelli OpenRouter.',
  probe_in_progress: 'Un’altra prova è già in corso: attendi che termini.',
  probe_rate_limited: 'Prova eseguita da poco: attendi circa un minuto prima di riprovare.',
  budget_exceeded: 'Budget mensile OpenRouter esaurito: la chiamata non è stata inviata.',
  NoCompliantEndpoint: 'Nessun endpoint del modello rispetta la policy dati (ZDR): scegli un altro modello o la modalità permissiva in Provider.',
};
const codeText = (code: string): string => SAVE_CODES[code] ?? code;
export function saveCodeMessage(error: unknown): string | null {
  return error instanceof RequestFailed ? SAVE_CODES[error.code] ?? null : null;
}

export interface ModeOption { mode: ReasoningMode; disabled: boolean; reason: string }

/** Modes the selected model's capabilities allow. Disabled ones carry a short reason; unknown capabilities allow only Off. */
export function modeOptions(caps: ReasoningCapabilityDto | null | undefined, cloud: boolean): ModeOption[] {
  const ok = (mode: ReasoningMode): ModeOption => ({ mode, disabled: false, reason: '' });
  const no = (mode: ReasoningMode, reason: string): ModeOption => ({ mode, disabled: true, reason });
  const onlyOff = (reason: string) => [ok('Off'), no('Effort', reason), no('Budget', reason), no('ModelDefault', reason)];
  if (!cloud) return onlyOff('Sparky usa l’impostazione del deploy');
  if (!caps) return onlyOff('capacità del modello non note: aggiorna il catalogo');
  if (!caps.supported) return onlyOff('il modello non supporta il reasoning');
  return [
    caps.mandatory ? no('Off', 'il modello ragiona sempre') : ok('Off'),
    caps.supportedEfforts.length ? ok('Effort') : no('Effort', 'nessun livello di effort dichiarato'),
    caps.supportsMaxTokens ? ok('Budget') : no('Budget', 'il modello non accetta un budget di token'),
    ok('ModelDefault'),
  ];
}

/** The current mode when still allowed, otherwise the first allowed one (after a model change): Off when possible. */
export function allowedMode(current: ReasoningMode, options: ModeOption[]): ReasoningMode {
  if (options.some(item => item.mode === current && !item.disabled)) return current;
  return options.find(item => !item.disabled)?.mode ?? 'Off';
}

export function capabilitySummary(model: ModelDto | undefined): string[] {
  const caps = model?.reasoning;
  if (!caps) return [];
  if (!caps.supported) return ['Reasoning: non supportato'];
  const parts = ['Reasoning: supportato'];
  if (caps.mandatory) parts.push('obbligatorio');
  if (caps.defaultEnabled) parts.push('attivo di default');
  parts.push(caps.supportsMaxTokens ? 'budget di token supportato' : 'budget di token non supportato');
  parts.push(caps.supportedEfforts.length ? `effort: ${caps.supportedEfforts.join(', ')}` : 'nessun effort dichiarato');
  return parts;
}

/** mode null = no explicit choice yet (legacy revision): the admin must pick one before saving. */
export interface ReasoningFields { mode: ReasoningMode | null; effort: string; budget: string; maxOut: string }

/** Parses a token field: empty is "absent" (null), anything that is not an integer is invalid (undefined). */
export function parseTokens(value: string): number | null | undefined {
  const text = value.trim();
  if (!text) return null;
  if (!/^\d{1,9}$/.test(text)) return undefined;
  return Number(text);
}

/**
 * Local validation with Italian messages; the server stays the authority (same limits). Returns '' when fine.
 * allowed = the modes the model's capabilities allow; defaultMax = the contract default, used as the upper bound when the
 * generation budget is empty (null when unknown: the server decides).
 */
export function validateFields(fields: ReasoningFields, cloud: boolean, allowed: ModeOption[], defaultMax: number | null): string {
  if (!cloud) return '';
  if (fields.mode === null) return 'Scegli il reasoning: la revisione precedente non ha un’impostazione esplicita.';
  const option = allowed.find(item => item.mode === fields.mode);
  if (!option || option.disabled) return `Il reasoning scelto non è disponibile per questo modello${option?.reason ? ': ' + option.reason : ''}.`;
  const out = parseTokens(fields.maxOut);
  if (out === undefined) return 'Il budget di generazione deve essere un numero intero di token.';
  if (out !== null && (out < MIN_TOKENS || out > MAX_OUTPUT)) return codeText('max_output_tokens_out_of_range');
  if (fields.mode === 'Effort' && !fields.effort) return 'Scegli il livello di effort.';
  if (fields.mode === 'Budget') {
    const budget = parseTokens(fields.budget);
    if (budget === null || budget === undefined) return 'Indica il budget di reasoning come numero intero di token.';
    if (budget < MIN_TOKENS) return codeText('reasoning_budget_out_of_range');
    const bound = out ?? defaultMax;
    if (bound !== null && budget > bound - MIN_TOKENS) return codeText('reasoning_budget_leaves_no_output_room');
  }
  return '';
}

/** Only call with a chosen mode (validateFields rejects null). */
export function reasoningRequest(fields: ReasoningFields): ReasoningRequest | null {
  switch (fields.mode) {
    case null: return null;
    case 'Effort': return { mode: 'Effort', effort: fields.effort };
    case 'Budget': return { mode: 'Budget', maxTokens: parseTokens(fields.budget) };
    default: return { mode: fields.mode };
  }
}

export function fieldsFromSelection(reasoning: { mode: string; effort: string | null; maxTokens: number | string | null } | null,
  maxOutputTokens: number | string | null): ReasoningFields {
  const mode = (['Off', 'Effort', 'Budget', 'ModelDefault'] as const).find(item => item === reasoning?.mode) ?? null;
  const budget = toNumber(reasoning?.maxTokens);
  const out = toNumber(maxOutputTokens);
  return { mode, effort: reasoning?.effort ?? '', budget: budget === null ? '' : String(budget), maxOut: out === null ? '' : String(out) };
}
