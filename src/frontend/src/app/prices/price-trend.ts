import { Component, computed, effect, ElementRef, input, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { day } from '../shared/dates';
import { plural } from '../shared/plural';
import { decimal, normalizedPrice, percent, signedPrice } from './price-display';
import { PointKind, statsOf, TrendSeries } from './price-series';

const height = 240;
const margin = { top: 14, right: 16, bottom: 34, left: 56 };
const kindLabels: Record<PointKind, string> = {
  regular: 'Prezzo ordinario', promo: 'Promozione', personal: 'Sconto personale', unknown: 'Promozione non nota',
};
let instances = 0;

function timeOf(date: string): number {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(date);
  return match ? Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])) : 0;
}

/**
 * Andamento di una serie omogenea di prezzi osservati: grafico SVG, statistiche con definizione esplicita e tabella dei valori
 * come alternativa testuale. Non interpola mai tra serie diverse e non calcola nulla su campioni non confrontabili.
 */
@Component({
  selector: 'bb-price-trend',
  imports: [RouterLink],
  templateUrl: './price-trend.html',
  styleUrl: './price-trend.css',
})
export class PriceTrend {
  private readonly frame = viewChild<ElementRef<HTMLElement>>('frame');
  readonly series = input.required<TrendSeries[]>();
  /** Personale: la tabella collega gli scontrini. Mercato: mai. */
  readonly scope = input<'personal' | 'market'>('personal');
  /** Vero se l'elenco ha altre pagine non ancora caricate: le statistiche valgono per le osservazioni caricate. */
  readonly partial = input(false);

  /** Id univoci per istanza: due grafici nella stessa pagina non condividono etichette accessibili. */
  protected readonly ids = (() => {
    const prefix = `bb-trend-${++instances}`;
    return { title: `${prefix}-title`, summary: `${prefix}-summary`, series: `${prefix}-series` };
  })();
  protected readonly chosen = signal('');
  protected readonly withoutPromotions = signal(false);
  protected readonly width = signal(560);
  protected readonly height = height;
  protected readonly kindLabels = kindLabels;
  protected readonly day = day;
  /** I punti del grafico sono prezzi normalizzati: due decimali in visualizzazione. */
  protected readonly normalizedPrice = normalizedPrice;
  protected readonly signedPrice = signedPrice;
  protected readonly percent = percent;

  protected readonly usable = computed(() => this.series().filter(item => item.points.length > 0));
  protected readonly current = computed(() => {
    const rows = this.usable();
    return rows.find(item => item.key === this.chosen()) ?? rows.find(item => item.points.length > 1) ?? rows[0] ?? null;
  });
  protected readonly points = computed(() => {
    const series = this.current();
    return series ? series.points.filter(point => !this.withoutPromotions() || (point.kind !== 'promo' && point.kind !== 'personal')) : [];
  });
  protected readonly stats = computed(() => statsOf(this.points()));
  protected readonly kinds = computed(() => [...new Set(this.points().map(point => point.kind))]);
  protected readonly hasPromotions = computed(() => !!this.current()?.points.some(point => point.kind === 'promo' || point.kind === 'personal'));
  /** L'opzione «escludi promozioni» ha tolto tutti i punti della serie: lo si dice invece di mostrare un grafico vuoto. */
  protected readonly emptiedByFilter = computed(() => this.withoutPromotions() && !!this.current()?.points.length && !this.points().length);

  protected readonly chart = computed(() => {
    const points = this.points();
    const width = this.width();
    const currency = this.current()?.currency ?? '';
    if (!points.length) return null;
    const left = margin.left;
    const right = width - margin.right;
    const top = margin.top;
    const bottom = height - margin.bottom;
    const amounts = points.map(point => point.amount);
    let low = Math.min(...amounts);
    let high = Math.max(...amounts);
    const spread = high - low || Math.max(Math.abs(high) * 0.1, 0.1);
    low -= spread * 0.1;
    high += spread * 0.1;
    const times = points.map(point => timeOf(point.date));
    const start = Math.min(...times);
    const end = Math.max(...times);
    const x = (time: number) => end === start ? (left + right) / 2 : left + (time - start) / (end - start) * (right - left);
    const y = (amount: number) => bottom - (amount - low) / (high - low) * (bottom - top);
    const dots = points.map(point => {
      const cx = x(timeOf(point.date));
      const cy = y(point.amount);
      return {
        cx, cy, kind: point.kind,
        diamond: `M${cx} ${cy - 6}L${cx + 6} ${cy}L${cx} ${cy + 6}L${cx - 6} ${cy}Z`,
        title: `${day(point.date)} · ${normalizedPrice(point.amount, currency)} · ${kindLabels[point.kind]}`,
      };
    });
    const yTicks = [0, 1, 2, 3].map(index => {
      const value = low + (high - low) * index / 3;
      return { y: y(value), label: decimal(value.toFixed(2), 2) };
    });
    const dates = [...new Set(points.map(point => point.date))].sort();
    const first = dates[0] ?? '';
    const last = dates[dates.length - 1] ?? '';
    const xTicks = first === last
      ? [{ x: x(timeOf(first)), label: day(first), anchor: 'middle' }]
      : [{ x: x(timeOf(first)), label: day(first), anchor: 'start' }, { x: x(timeOf(last)), label: day(last), anchor: 'end' }];
    // I punti sono già in ordine di data (e di id a parità di data): la linea li segue nello stesso ordine.
    const path = dots.map((dot, index) => `${index ? 'L' : 'M'}${dot.cx} ${dot.cy}`).join('');
    return { left, right, top, bottom, dots, yTicks, xTicks, path };
  });

  protected readonly summary = computed(() => {
    const series = this.current();
    const stats = this.stats();
    if (!series || !stats) return '';
    return `Andamento di ${series.label}, in ${series.currency} per ${series.unit}: ${plural(stats.count, 'osservazione', 'osservazioni')} dal ${day(stats.first.date)} al ${day(stats.last.date)}, `
      + `ultimo ${normalizedPrice(stats.last.amount, series.currency)}, minimo ${normalizedPrice(stats.min.amount, series.currency)}, massimo ${normalizedPrice(stats.max.amount, series.currency)}.`;
  });

  constructor() {
    effect(onCleanup => {
      const element = this.frame()?.nativeElement;
      if (!element || typeof ResizeObserver === 'undefined') return;
      const apply = () => this.width.set(Math.max(280, Math.floor(element.clientWidth)));
      apply();
      const observer = new ResizeObserver(apply);
      observer.observe(element);
      onCleanup(() => observer.disconnect());
    });
  }

  protected seriesName(item: TrendSeries): string {
    return `${item.label} · ${item.currency} per ${item.unit} (${item.points.length} ${item.points.length === 1 ? 'osservazione' : 'osservazioni'})`;
  }
}
