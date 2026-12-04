import type { MarketPriceView, PersonalPriceView, PricePromotion, PriceSeriesBasis } from '../api/generated/types.gen';
import { describeChainStore } from '../shared/store-text';
import { basisUnit } from './price-display';

export type PointKind = 'regular' | 'promo' | 'personal' | 'unknown';

export interface TrendPoint {
  /** Identità stabile del punto, per un ordine deterministico a parità di data. */
  id: string;
  date: string;
  amount: number;
  kind: PointKind;
  place: string;
  /** Solo per i prezzi personali: il mercato non rimanda mai agli scontrini di altri. */
  receiptId?: string;
}

/**
 * Una serie è identificata dalla chiave opaca del server (`seriesKey`): stessa identità di prodotto, base, unità, valuta e,
 * per le confezioni, formato. Il client non la interpreta né la costruisce: raggruppa soltanto per chiave.
 */
export interface TrendSeries {
  key: string;
  label: string;
  unit: string;
  currency: string;
  points: TrendPoint[];
}

export interface TrendStats {
  count: number;
  first: TrendPoint;
  last: TrendPoint;
  min: TrendPoint;
  max: TrendPoint;
  average: number;
  change: number;
  changePercent: number | null;
}

interface Building {
  key: string;
  basis: PriceSeriesBasis;
  currency: string;
  names: string[];
  points: TrendPoint[];
}

function compare(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

/** Ordine per data e, a parità di data, per identità del punto: stesso ordine a ogni caricamento e in ogni pagina. */
function order(a: TrendPoint, b: TrendPoint): number {
  return compare(a.date, b.date) || compare(a.id, b.id);
}

function add(map: Map<string, Building>, key: string, basis: PriceSeriesBasis, currency: string, name: string, point: TrendPoint): void {
  const series = map.get(key) ?? { key, basis, currency, names: [], points: [] };
  if (!series.names.includes(name)) series.names.push(name);
  series.points.push(point);
  map.set(key, series);
}

/** Una serie può riunire prodotti della stessa famiglia verificata: l'etichetta lo dice invece di nasconderlo. */
function label(names: readonly string[]): string {
  const [first = 'Prodotto', ...others] = names;
  if (!others.length) return first;
  return `${first} e ${others.length === 1 ? 'un altro prodotto' : `altri ${others.length} prodotti`} della stessa famiglia`;
}

function finish(map: Map<string, Building>): TrendSeries[] {
  const rows = [...map.values()].map(series => ({
    key: series.key, label: label(series.names), unit: basisUnit(series.basis), currency: series.currency,
    points: [...series.points].sort(order),
  }));
  return rows.sort((a, b) => b.points.length - a.points.length || a.label.localeCompare(b.label, 'it') || compare(a.key, b.key));
}

/** Condizione dei propri acquisti; un valore non previsto è trattato come promozione non nota, mai come prezzo ordinario. */
export function personalPointKind(promotion: PricePromotion): PointKind {
  switch (promotion) {
    case 'Regular': return 'regular';
    case 'GeneralPromotion': return 'promo';
    case 'Personal': return 'personal';
    default: return 'unknown';
  }
}

/**
 * Condizione di un'osservazione di mercato. `Personal` è il prezzo di scaffale con lo sconto personale escluso dal dato
 * (la policy di confronto del server lo tratta come ordinario), quindi non è un punto in promozione.
 */
export function marketPointKind(promotion: PricePromotion): PointKind {
  switch (promotion) {
    case 'Regular': case 'Personal': return 'regular';
    case 'GeneralPromotion': return 'promo';
    default: return 'unknown';
  }
}

function positive(amount: string): number | null {
  const value = Number(amount);
  return Number.isFinite(value) && value > 0 ? value : null;
}

/**
 * Serie dai propri acquisti: ogni prezzo unitario con `seriesKey` del server entra nella sua serie (una riga con più basi
 * alimenta più serie, mai la stessa due volte). Righe non identificate o senza quantità documentata non hanno chiave:
 * restano solo nell'elenco con il netto della riga. I resi non sono prezzi d'acquisto.
 */
export function personalSeries(rows: readonly PersonalPriceView[]): TrendSeries[] {
  const map = new Map<string, Building>();
  for (const row of rows) {
    if (row.kind === 'Return') continue;
    const verified = !!(row.chain || row.storeAddress || row.storeCity);
    const place = verified ? describeChainStore(row.chain, { address: row.storeAddress, city: row.storeCity })
      : row.printedMerchant || 'Punto vendita non verificato';
    for (const price of row.prices) {
      const amount = positive(price.amount);
      if (!price.seriesKey || amount === null) continue;
      add(map, price.seriesKey, price.seriesBasis, row.currency, row.productName ?? row.name ?? 'Prodotto', {
        id: row.lineId, date: row.date, amount, place, receiptId: row.receiptId, kind: personalPointKind(row.promotion),
      });
    }
  }
  return finish(map);
}

/**
 * Serie dal mercato condiviso, solo per `seriesKey` del server: un prezzo a confezione senza formato verificato non ha chiave
 * e resta nella tabella. Mai un collegamento agli scontrini.
 */
export function marketSeries(rows: readonly MarketPriceView[]): TrendSeries[] {
  const map = new Map<string, Building>();
  for (const row of rows) {
    const amount = positive(row.normalizedPrice);
    if (!row.seriesKey || amount === null) continue;
    add(map, row.seriesKey, row.seriesBasis, row.currency, row.merchandiseName ?? row.productName, {
      // Il mercato non espone un id di osservazione: identità composta dai campi pubblici dell'osservazione.
      id: [row.date, row.storeId, row.formatId ?? '', row.saleQuantity, row.unitSalePrice, row.normalizedPrice].join('|'),
      date: row.date, amount, place: describeChainStore(row.chainName, { address: row.storeAddress, city: row.storeCity }),
      kind: marketPointKind(row.promotion),
    });
  }
  return finish(map);
}

export function statsOf(points: readonly TrendPoint[]): TrendStats | null {
  const first = points[0];
  const last = points[points.length - 1];
  if (!first || !last) return null;
  let min = first;
  let max = first;
  let sum = 0;
  for (const point of points) {
    if (point.amount < min.amount) min = point;
    if (point.amount > max.amount) max = point;
    sum += point.amount;
  }
  const change = last.amount - first.amount;
  return {
    count: points.length, first, last, min, max, average: sum / points.length, change,
    changePercent: first.amount > 0 ? change / first.amount * 100 : null,
  };
}
