import { ActivatedRoute, ParamMap, Params, Router } from '@angular/router';

/**
 * Filtri delle pagine dei prezzi nell'indirizzo: si leggono da `queryParamMap` e si scrivono con una navigazione
 * `merge`, così Indietro/Avanti, ricarica e link condivisi riportano esattamente gli stessi filtri applicati.
 * I valori letti sono solo quelli ammessi; il resto viene ignorato e lo valida comunque il server.
 */

const isoDay = /^\d{4}-\d{2}-\d{2}$/;
const currencyCode = /^[A-Za-z]{3}$/;

export function textParam(params: ParamMap, name: string, max = 160): string | undefined {
  const value = params.get(name)?.trim();
  return value ? value.slice(0, max) : undefined;
}

/** Identificativi opachi del server (id, cursori di gruppo): mai interpretati, solo limitati in lunghezza e caratteri. */
export function idParam(params: ParamMap, name: string): string | undefined {
  const value = params.get(name)?.trim();
  return value && /^[A-Za-z0-9:_-]{1,128}$/.test(value) ? value : undefined;
}

export function dayParam(params: ParamMap, name: string): string | undefined {
  const value = params.get(name)?.trim();
  return value && isoDay.test(value) ? value : undefined;
}

export function currencyParam(params: ParamMap, name = 'valuta'): string | undefined {
  const value = params.get(name)?.trim();
  return value && currencyCode.test(value) ? value.toUpperCase() : undefined;
}

/** Valuta usata quando l'indirizzo non ne indica una. */
export const defaultCurrency = 'EUR';

/** Valuta da scrivere nell'indirizzo: quella di default non si scrive, così l'indirizzo cambia solo per un filtro reale. */
export function currencyQuery(value: string | null | undefined): string | null {
  const code = value?.trim().toUpperCase();
  return code && code !== defaultCurrency ? code : null;
}

export function oneOf<T extends string>(params: ParamMap, name: string, allowed: readonly T[]): T | undefined {
  const value = params.get(name);
  return allowed.find(item => item === value);
}

export function flagParam(params: ParamMap, name: string): boolean {
  return params.get(name) === 'si';
}

/** Periodo invertito: la pagina lo segnala e non interroga il server. */
export function invertedPeriod(from: string | undefined, to: string | undefined): boolean {
  return !!from && !!to && from > to;
}

export const invertedPeriodMessage = 'La data finale deve coincidere o seguire quella iniziale.';

/** Valore di un campo di un form inviato, senza spazi; vuoto diventa `null` (cioè «togli il parametro»). */
export function formValue(form: FormData, name: string): string | null {
  const value = form.get(name);
  return typeof value === 'string' && value.trim() ? value.trim() : null;
}

/**
 * Applica i filtri all'indirizzo (merge con gli altri parametri, `null` rimuove). La pagina ricarica da sé quando cambiano i
 * filtri INTERPRETATI (`read`); se restano uguali (stesso indirizzo, oppure solo parametri ignorati o equivalenti) nessun
 * cambiamento la farebbe ripartire, quindi si chiama `reload`: così «Mostra» ricarica sempre i dati.
 */
export async function applyQuery<T extends object>(router: Router, route: ActivatedRoute, params: Params,
  read: (params: ParamMap) => T, reload: () => void): Promise<void> {
  const target = router.createUrlTree([], { relativeTo: route, queryParams: params, queryParamsHandling: 'merge' });
  const unchanged = sameQuery(read(target.queryParamMap), read(route.snapshot.queryParamMap));
  if (router.serializeUrl(target) !== router.url && !(await router.navigateByUrl(target))) return;
  if (unchanged) reload();
}

/** Confronto strutturale di due filtri letti dall'indirizzo, per non ricaricare quando cambia solo un altro parametro. */
export function sameQuery<T extends object>(a: T, b: T): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}
