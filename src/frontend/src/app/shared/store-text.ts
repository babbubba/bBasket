import type { StoreEvidence } from '../api/generated/types.gen';
import type { ProblemContext } from './problems';

/**
 * Unica fonte dei testi italiani su insegne e punti vendita: motivi del riconoscimento, stati dell'associazione a scontrini
 * pubblicati, motivi delle voci sospese del catalogo e formattazione di un punto vendita. Nessun dato viene inventato.
 */

/** Motivi con cui il riconoscimento non ha assegnato un punto vendita (anche nel pannello dei prodotti). */
const storeReasons: Readonly<Record<string, string>> = {
  UnknownChain: 'L’insegna stampata non è ancora nel catalogo.',
  AmbiguousChain: 'Più insegne corrispondono al nome dell’esercente.',
  NoMerchantName: 'Manca il nome dell’esercente.',
  NoStoreMatch: 'Nessun punto vendita corrisponde ai dati stampati.',
  StoreConflict: 'Codice e indirizzo stampati indicano punti vendita diversi.',
  StoreAddressAmbiguous: 'Lo stesso indirizzo corrisponde a più punti vendita.',
  StoreCodeUnknown: 'Il codice del punto vendita stampato non è nel catalogo per questa insegna.',
  StoreCandidatesOnly: 'Nessuna corrispondenza esatta: i punti vendita indicati sono solo simili, sceglilo tu.',
  ResolutionUnavailable: 'Riconoscimento automatico non disponibile.',
};

/** Etichetta di un motivo del riconoscimento del punto vendita, oppure `null` se il codice non riguarda il punto vendita. */
export function storeReasonLabel(code: string): string | null {
  return storeReasons[code] ?? null;
}

export function storeReason(code: string): string {
  return storeReasonLabel(code) ?? 'Richiede una verifica.';
}

/** Perché uno scontrino dell'anteprima di associazione non è selezionabile. */
const pendingReasons: Readonly<Record<string, string>> = {
  ReceiptVoided: 'Lo scontrino è annullato.',
  WorkingDraftOpen: 'Ha una bozza aperta: confermala o annullala prima.',
  NoPublishedRevision: 'Non ha una revisione pubblicata.',
  StoreChainMismatch: 'Appartiene a un’altra insegna rispetto al punto vendita scelto.',
};

export function relinkPendingReason(code: string | null | undefined): string {
  return pendingReasons[code ?? ''] ?? 'Richiede una verifica.';
}

/** Motivi per cui un record del catalogo è in revisione (scheda «Record sospesi» del curatore). */
const reviewReasons: Readonly<Record<string, string>> = {
  SourceRevoked: 'L’unica fonte autorizzata ha revocato la condivisione: il record non è più usato finché non lo ripristini.',
  BackfillKeyCollision: 'Dopo l’aggiornamento delle chiavi di confronto ha lo stesso nome o indirizzo di un altro record: «Ripristina» lo conferma come distinto, «Rendi obsoleto» lo ritira.',
};

export function catalogReviewReason(code: string): string {
  return reviewReasons[code] ?? 'Il record richiede una verifica.';
}

const matchLabels: Readonly<Record<string, string>> = { Code: 'codice del punto vendita', Address: 'indirizzo', Chain: 'insegna' };

export function storeMatches(matches: readonly string[]): string {
  return matches.map(item => matchLabels[item]).filter(Boolean).join(' e ');
}

export interface StoreParts { address?: string | null; city?: string | null; postalCode?: string | null; storeCode?: string | null }

/** Unico formato di un punto vendita: indirizzo, CAP, città e codice. Mai inventa un dato assente. */
export function describeStore(store: StoreParts): string {
  const place = [store.postalCode, store.city].filter(Boolean).join(' ');
  const parts = [store.address, place].filter(Boolean);
  const text = parts.join(', ') || 'Indirizzo non indicato';
  return store.storeCode ? `${text} (codice ${store.storeCode})` : text;
}

/** Punto vendita verificato preceduto dalla sua insegna, quando nota: «Insegna · indirizzo, CAP città (codice …)». */
export function describeChainStore(chain: string | null | undefined, store: StoreParts): string {
  return chain ? `${chain} · ${describeStore(store)}` : describeStore(store);
}

/**
 * Testo per la ricerca dei punti vendita del server: vuoto significa «nessun filtro» (`null`); un testo senza almeno una parola
 * di 2 caratteri dopo la piegatura del server lo rifiuta (422 `invalid_catalog_text`), quindi non è ancora cercabile
 * (`undefined`). Il testo inviato resta quello digitato: la piegatura serve solo a decidere, il server la rifà.
 */
export function storeSearchText(text: string): string | null | undefined {
  const q = text.trim();
  if (!q) return null;
  return searchWords(q).some(word => word.length >= 2) ? q : undefined;
}

export const storeSearchHint = 'Scrivi almeno 2 lettere o cifre di indirizzo, città, CAP o codice.';

/** Per le ricerche dei punti vendita: il testo rifiutato dal server si spiega con lo stesso suggerimento mostrato accanto al campo. */
export const storeSearchContext: ProblemContext = { codes: { invalid_catalog_text: storeSearchHint } };

/** Abbreviazioni iniziali del tipo di via che il server espande (VIA, VIALE, PIAZZA…): sono sempre una parola cercabile. */
const streetType = /^(?:V\.LE\.?(?![A-Z])|VLE\.|P\.ZZA\.?(?![A-Z])|P\.ZA\.?(?![A-Z])|PZZA\.|PZA\.|C\.SO\.?(?![A-Z])|CSO\.|L\.GO\.?(?![A-Z])|LGO\.|STR\.|LOC\.|FRAZ\.|V\.)/;

/**
 * Parole di ricerca piegate come `AddressNormalizer.SearchWords` del server (`address-norm-v1`): indicatori ordinali `º ª °`
 * tolti, NFKC, segni diacritici (Mn) tolti, maiuscole carattere per carattere, punteggiatura in spazi, `S N C` → `SNC`,
 * marcatore civico `N` davanti al numero tolto, lettera civica unita al numero (`12 B` → `12B`). Basta sapere se resta una parola di 2+ caratteri: è il controllo usato
 * prima di chiamare il server, che resta l'unico giudice (il suo 422 si spiega con {@link storeSearchContext}).
 */
function searchWords(raw: string): string[] {
  const compatible = raw.replace(/[ºª°]/g, ' ').normalize('NFKC').normalize('NFD').replace(/\p{Mn}/gu, '');
  // Maiuscola carattere per carattere senza espansioni (ß resta ß, come `char.ToUpperInvariant`).
  const upper = Array.from(compatible, char => { const up = char.toUpperCase(); return up.length === char.length ? up : char; })
    .join('').normalize('NFC').trim();
  if (!upper) return [];
  if (streetType.test(upper)) return ['VIA'];
  // .NET piega per unità UTF-16: un carattere fuori dal piano base (coppia surrogata) non è lettera né cifra.
  return upper.replace(/[^\p{L}\p{Nd}]|[\u{10000}-\u{10FFFF}]/gu, ' ').replace(/ {2,}/g, ' ').trim()
    .replace(/(?<![A-Z0-9])S N C(?![A-Z0-9])/g, 'SNC')
    .replace(/(?<![A-Z0-9])N (?=\d)/g, '')
    .replace(/(?<![A-Z0-9])(\d{1,4}) ([A-Z])(?![A-Z0-9])/g, '$1$2')
    .split(' ').filter(Boolean);
}

/** Vincoli dei campi che dipendono dal paese: CAP e partita IVA numerici solo dove lo sono davvero (Italia). */
export function retailerFieldRules(country: string | null | undefined): { postalMax: number; postalMode: string; vatMode: string } {
  const italian = (country ?? '').trim().toUpperCase() === 'IT';
  return italian ? { postalMax: 5, postalMode: 'numeric', vatMode: 'numeric' } : { postalMax: 16, postalMode: 'text', vatMode: 'text' };
}

export interface EvidenceChip { key: string; text: string; tone: 'ok' | 'warn' | 'muted'; }

function chip(key: string, noun: string, differs: string, value: boolean | null | undefined): EvidenceChip {
  if (value === true) return { key, text: `${noun} coincide`, tone: 'ok' };
  if (value === false) return { key, text: `${noun} ${differs}`, tone: 'warn' };
  return { key, text: `${noun} non confrontabile`, tone: 'muted' };
}

/** Prove a favore o contro un candidato. Il valore null significa «non confrontabile», non «diverso». */
export function evidenceChips(evidence: StoreEvidence | null | undefined): EvidenceChip[] {
  if (!evidence) return [];
  return [
    chip('postalCode', 'CAP', 'diverso', evidence.postalCode),
    chip('city', 'Città', 'diversa', evidence.city),
    chip('civic', 'Civico', 'diverso', evidence.civic),
    chip('storeCode', 'Codice del punto vendita', 'diverso', evidence.storeCode),
    chip('vat', 'Partita IVA', 'diversa', evidence.vat),
  ];
}
