import type { StoreEvidence } from '../api/generated/types.gen';

/** Etichette italiane dei motivi con cui il riconoscimento non ha assegnato un punto vendita. */
const storeReasons: Record<string, string> = {
  UnknownChain: 'L’insegna stampata non è ancora nel catalogo.',
  AmbiguousChain: 'Più insegne corrispondono al nome dell’esercente.',
  NoMerchantName: 'Manca il nome dell’esercente.',
  NoStoreMatch: 'Nessun punto vendita corrisponde ai dati stampati.',
  StoreConflict: 'Codice e indirizzo stampati indicano punti vendita diversi.',
  StoreAddressAmbiguous: 'Lo stesso indirizzo corrisponde a più punti vendita.',
  StoreCodeUnknown: 'Il codice negozio stampato non è nel catalogo per questa insegna.',
  StoreCandidatesOnly: 'Nessuna corrispondenza esatta: i punti vendita indicati sono solo simili, sceglilo tu.',
  ResolutionUnavailable: 'Riconoscimento automatico non disponibile.',
};

export function storeReason(code: string): string {
  return storeReasons[code] ?? 'Richiede una verifica.';
}

const matchLabels: Record<string, string> = { Code: 'codice negozio', Address: 'indirizzo', Chain: 'insegna' };

export function storeMatches(matches: readonly string[]): string {
  return matches.map(item => matchLabels[item]).filter(Boolean).join(' e ');
}

/** Riga leggibile di un punto vendita: indirizzo, CAP, città e codice. Mai inventa un dato assente. */
export function describeStore(store: { address?: string | null; city?: string | null; postalCode?: string | null; storeCode?: string | null }): string {
  const place = [store.postalCode, store.city].filter(Boolean).join(' ');
  const parts = [store.address, place].filter(Boolean);
  const text = parts.join(', ') || 'Indirizzo non indicato';
  return store.storeCode ? `${text} (codice ${store.storeCode})` : text;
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
    chip('storeCode', 'Codice negozio', 'diverso', evidence.storeCode),
    chip('vat', 'Partita IVA', 'diversa', evidence.vat),
  ];
}
