import { explainProblem, type ProblemContext } from '../shared/problems';

/**
 * Contesto degli scontrini per gli stati senza un codice riconosciuto: il messaggio nomina lo scontrino, la bozza o le immagini
 * (i caricamenti sono l'unica fonte di 413 e 415 qui). Tutti i codici vengono dal catalogo comune di `shared/problems`, salvo
 * i testi propri di un'azione passati in `codes`.
 */
const receiptContext: ProblemContext = {
  statuses: {
    409: 'Operazione in conflitto con lo stato corrente. Controlla lo scontrino e riprova.',
    412: 'La versione è cambiata. Ricarica lo scontrino prima di modificare la bozza.',
    413: 'L’immagine o il gruppo di immagini supera il limite di caricamento.',
    415: 'Formato immagine non supportato. Scegli JPEG, PNG o WebP.',
    422: 'Controlla i dati inseriti e le anomalie prima di riprovare.',
  },
};

export function explain(error: unknown, codes?: ProblemContext['codes']): string {
  return explainProblem(error, codes ? { ...receiptContext, codes } : receiptContext);
}
