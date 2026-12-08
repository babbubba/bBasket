/**
 * Preferenze della revisione di un singolo browser (comodità per chi guarda, non stato da conservare): larghezza del pannello
 * originale, densità compatta, filtro «Da verificare» e immagine mostrata (normalizzata o originale). Lo storage può mancare o lanciare eccezioni (finestra privata, dati
 * bloccati): ogni accesso è protetto e la pagina funziona con i valori predefiniti.
 */
export interface ReviewPreferences {
  /** Larghezza del pannello originale, in percentuale dell'area di lavoro. */
  ratio: number;
  /** Righe da 32 px (predefinito) invece che da 40 px. */
  compact: boolean;
  /** Mostra solo le righe da verificare. */
  flaggedOnly: boolean;
  /** Immagine preferita: la pagina normalizzata (predefinita, quando esiste) o l'originale. */
  imageView: 'normalized' | 'original';
}

export const ratioBounds = { min: 25, max: 65, initial: 42 } as const;
const storageKey = 'bbasket.review.v1';
const defaults: ReviewPreferences = { ratio: ratioBounds.initial, compact: true, flaggedOnly: false, imageView: 'normalized' };

export function clampRatio(value: number): number {
  return Math.round(Math.min(ratioBounds.max, Math.max(ratioBounds.min, value)));
}

export function readReviewPreferences(): ReviewPreferences {
  try {
    const stored = JSON.parse(window.localStorage.getItem(storageKey) ?? 'null') as Partial<ReviewPreferences> | null;
    if (!stored || typeof stored !== 'object') return { ...defaults };
    return {
      ratio: typeof stored.ratio === 'number' && Number.isFinite(stored.ratio) ? clampRatio(stored.ratio) : defaults.ratio,
      compact: typeof stored.compact === 'boolean' ? stored.compact : defaults.compact,
      flaggedOnly: typeof stored.flaggedOnly === 'boolean' ? stored.flaggedOnly : defaults.flaggedOnly,
      imageView: stored.imageView === 'original' ? 'original' : defaults.imageView,
    };
  } catch {
    return { ...defaults };
  }
}

export function writeReviewPreferences(value: ReviewPreferences): void {
  try {
    window.localStorage.setItem(storageKey, JSON.stringify(value));
  } catch {
    // Storage non disponibile: la preferenza resta valida finché la pagina è aperta.
  }
}
