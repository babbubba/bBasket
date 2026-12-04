/** Valore del parametro `sezione` che apre il pannello del punto vendita (`/?scontrino=<id>&sezione=punto-vendita`). */
export const storeSection = 'punto-vendita';

/** Parametri del collegamento a uno scontrino; `store` apre direttamente il pannello del punto vendita. */
export function receiptLink(receiptId: string, store = false): Record<string, string> {
  return store ? { scontrino: receiptId, sezione: storeSection } : { scontrino: receiptId };
}
