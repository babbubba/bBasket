/** Nome concordato con il numero: `noun(1, 'scontrino', 'scontrini')` → «scontrino», ogni altro valore → «scontrini». */
export function noun(count: number | string | null | undefined, one: string, many: string): string {
  return Number(count ?? 0) === 1 ? one : many;
}

/** Numero seguito dal nome concordato: «1 scontrino», «3 scontrini», «0 righe». */
export function plural(count: number | string | null | undefined, one: string, many: string): string {
  return `${count ?? 0} ${noun(count, one, many)}`;
}
