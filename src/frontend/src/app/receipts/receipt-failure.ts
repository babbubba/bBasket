import type { ReceiptExtractionFailureView, ReprocessReasoningView, ReprocessSpecialistView } from '../api/generated/types.gen';

/** Cause (`errorCode` del job di estrazione) con il testo italiano mostrato all'utente. */
const jobErrorTexts: Readonly<Record<string, string>> = {
  ReasoningBudgetExhausted: 'Il modello ha esaurito il budget di generazione ragionando, senza produrre una risposta. Riprova con un budget maggiore o senza ragionamento.',
  ExtractionTruncated: 'La risposta del modello è stata troncata al limite di generazione. Aumenta il budget o scegli un altro modello.',
  InvalidOutput: 'Il modello ha risposto in un formato non valido. Riprova o inserisci le righe a mano.',
  ProviderFailure: 'Il provider AI non ha risposto correttamente (errore, non disponibile o funzione non supportata). Riprova più tardi.',
  NoCompliantEndpoint: 'Nessun endpoint del provider rispetta la policy dati per il modello scelto. Chiedi all’amministratore di cambiare modello o policy dal pannello AI.',
  StageFailed: 'La lettura delle immagini non è riuscita. Riprova o inserisci le righe a mano.',
  Transient: 'Errore temporaneo: i tentativi automatici sono terminati. Riprova tra poco.',
  BudgetExceeded: 'Limite di chiamate AI del lavoro raggiunto prima di leggere lo scontrino.',
  DeadlineExpired: 'Tempo massimo di elaborazione scaduto. Riprova.',
  RecoveryMissing: 'Elaborazione interrotta prima del termine. Riprova.',
  TargetChanged: 'Elaborazione annullata: la bozza è cambiata nel frattempo.',
  AuthorizationRevoked: 'Elaborazione annullata: l’accesso allo scontrino è stato revocato.',
};
const genericFailure = 'L’estrazione automatica non è riuscita. Riprova o inserisci le righe a mano.';

/** Avvisi per segmento dell'estrazione e anomalia di conferma (`NoLinesExtracted`), tutti con testo proprio. */
export const extractionWarningTexts: Readonly<Record<string, string>> = {
  Truncated: 'Una parte della risposta del modello è stata troncata: potrebbero mancare righe.',
  ReasoningBudgetExhausted: 'Per una parte dello scontrino il modello ha esaurito il budget ragionando: potrebbero mancare righe.',
  IncompleteCoverage: 'Lettura incompleta: controlla che non manchino righe.',
  ExtractionFailed: 'Una parte dello scontrino non è stata letta: controlla le righe con la foto.',
  NoLinesExtracted: 'Nessuna riga estratta: aggiungi almeno una riga o riprova l’estrazione.',
};

export const incompleteBanner = 'Lettura incompleta: controlla che non manchino righe';

export function jobErrorText(code: string | null | undefined): string {
  return (code && jobErrorTexts[code]) || genericFailure;
}

const specialistNames: Readonly<Record<string, string>> = {
  ReceiptTranscriber: 'Trascrizione',
  ReceiptExtractor: 'Estrazione righe',
  ProductResolver: 'Riconoscimento prodotti',
  MerchandiseClassifier: 'Classificazione merceologica',
};

export function specialistName(code: string): string { return specialistNames[code] ?? code; }

/** Riga tecnica per chi vuole capire cosa è successo: solo i dati presenti, mai prompt o testo del modello. */
export function failureDetail(failure: ReceiptExtractionFailureView | null | undefined): string {
  if (!failure) return '';
  const parts: string[] = [];
  if (failure.specialist) parts.push(specialistName(failure.specialist));
  const target = [failure.provider, failure.model].filter(Boolean).join(' / ');
  if (target) parts.push(target);
  if (failure.finishReason) parts.push(`fine generazione: ${failure.finishReason}`);
  if (failure.reasoningTokens != null) parts.push(`token di ragionamento: ${failure.reasoningTokens}`);
  if (failure.outputTokens != null) parts.push(`token in uscita: ${failure.outputTokens}`);
  const segments = [...new Set(failure.segmentErrors)];
  if (segments.length) parts.push(`errori di sezione: ${segments.join(', ')}`);
  return parts.join(' · ');
}

const unspecifiedReasoning = 'non specificato (revisione precedente)';

/** Local providers (Sparky, Fake) take reasoning from the deploy settings: never "not specified" for them. */
export function reasoningLabel(reasoning: ReprocessReasoningView | null | undefined, provider?: string | null): string {
  if (provider && provider !== 'OpenRouter') return provider === 'Sparky' ? 'impostazione del deploy (Sparky)' : 'impostazione del deploy';
  if (!reasoning) return unspecifiedReasoning;
  switch (reasoning.mode) {
    case 'Off': return 'Disattivato';
    case 'Effort': return reasoning.effort ? `Effort ${reasoning.effort}` : 'Effort';
    case 'Budget': return reasoning.maxTokens != null ? `Budget ${reasoning.maxTokens} token` : 'Budget';
    case 'ModelDefault': return 'Default del modello';
    default: return unspecifiedReasoning;
  }
}

export function budgetLabel(specialist: ReprocessSpecialistView): string {
  return specialist.maxOutputTokens == null ? 'predefinito del contratto' : `${specialist.maxOutputTokens} token`;
}

const unavailableReasons: Readonly<Record<string, string>> = {
  ai_configuration_unavailable: 'Nessun provider AI è disponibile per la lettura delle immagini: controlla la configurazione dal pannello AI.',
  processing_unavailable: 'L’elaborazione delle immagini non è al momento disponibile.',
};

export function unavailableText(reason: string | null | undefined): string {
  return (reason && unavailableReasons[reason]) || reason || 'La rielaborazione non è al momento disponibile.';
}
