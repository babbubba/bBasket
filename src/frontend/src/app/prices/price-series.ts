import type { MarketPriceView, PersonalPriceView } from '../api/generated/types.gen';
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

/** Una serie ha una sola base, un solo prodotto (e formato per i prezzi a confezione) e una sola valuta. */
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

function compare(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

/** Ordine per data e, a parità di data, per identità del punto: stesso ordine a ogni caricamento e in ogni pagina. */
function order(a: TrendPoint, b: TrendPoint): number {
  return compare(a.date, b.date) || compare(a.id, b.id);
}

function add(map: Map<string, TrendSeries>, key: string, label: string, basis: string, currency: string, point: TrendPoint): void {
  const series = map.get(key) ?? { key, label, unit: basisUnit(basis), currency, points: [] };
  series.points.push(point);
  map.set(key, series);
}

function finish(map: Map<string, TrendSeries>): TrendSeries[] {
  const rows = [...map.values()];
  for (const series of rows) series.points.sort(order);
  return rows.sort((a, b) => b.points.length - a.points.length || a.label.localeCompare(b.label, 'it') || compare(a.key, b.key));
}

/*
 * FASE 2 (B2-fix, client rigenerato): `seriesKey` e `seriesBasis` diventano campi tipizzati di ogni prezzo personale e di
 * mercato. Allora: `seriesKeyOf` legge `row.seriesKey`, la base del punto è `row.seriesBasis` (niente ricerca nella chiave),
 * `marketSeries` usa solo `row.seriesKey` (via la chiave costruita qui) e `pointKind` ricade su `unknown`.
 */

/** Chiave di serie assegnata dal server (prodotto, base, unità, valuta e formato per le confezioni): mai ricostruita qui. */
function seriesKeyOf(row: object): string | null {
  const key = (row as { seriesKey?: unknown }).seriesKey;
  return typeof key === 'string' && key ? key : null;
}

/** Condizione del prezzo: accetta sia i valori attuali del server sia la futura classificazione Regular/GeneralPromotion/Personal/Unknown. */
export function pointKind(promotion: string): PointKind {
  switch (promotion) {
    case 'Discounted': case 'GeneralPromotion': return 'promo';
    case 'Personal': return 'personal';
    case 'Unknown': return 'unknown';
    default: return 'regular';
  }
}

/**
 * Serie dai propri acquisti, solo per `seriesKey` del server: righe con prodotto verificato, quantità documentata e prezzo
 * confrontabile. Le righe non identificate o senza quantità documentata non entrano mai in una serie (il netto resta nell'elenco).
 */
export function personalSeries(rows: readonly PersonalPriceView[]): TrendSeries[] {
  const map = new Map<string, TrendSeries>();
  for (const row of rows) {
    const key = seriesKeyOf(row);
    if (!key || !row.comparable || !row.productId || row.kind === 'Return' || row.quantityOrigin === 'Unknown') continue;
    const price = row.prices.length === 1 ? row.prices[0] : row.prices.find(item => key.includes(item.basis));
    if (!price) continue;
    const amount = Number(price.amount);
    if (!Number.isFinite(amount) || amount <= 0) continue;
    const place = [row.chain, row.storeCity].filter(Boolean).join(' · ') || row.printedMerchant || 'Punto vendita non verificato';
    add(map, key, row.productName ?? row.name ?? 'Prodotto', price.basis, row.currency, {
      id: row.lineId, date: row.date, amount, place, receiptId: row.receiptId, kind: pointKind(row.promotion),
    });
  }
  return finish(map);
}

/** Serie dal mercato condiviso: un prodotto per serie, mai un collegamento agli scontrini. */
export function marketSeries(rows: readonly MarketPriceView[]): TrendSeries[] {
  const map = new Map<string, TrendSeries>();
  for (const row of rows) {
    const amount = Number(row.normalizedPrice);
    if (!Number.isFinite(amount) || amount <= 0) continue;
    const key = seriesKeyOf(row)
      ?? [row.productId, row.basis, row.normalizedUnit, row.currency, row.basis === 'Pack' ? row.formatId ?? '' : ''].join('|');
    add(map, key, row.productName, row.basis, row.currency, {
      // Il mercato non espone un id di osservazione: identità composta dai campi pubblici dell'osservazione.
      id: [row.date, row.storeId, row.formatId ?? '', row.saleQuantity, row.unitSalePrice, row.normalizedPrice].join('|'),
      date: row.date, amount, place: [row.chainName, row.storeCity].filter(Boolean).join(' · '),
      kind: row.promotion === 'GeneralPromotion' ? 'promo' : 'regular',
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
