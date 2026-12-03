export function decimal(value: string, minimumFraction = 0): string {
  const [whole = '', fraction = ''] = value.split('.');
  const digits = fraction.replace(/0+$/, '').padEnd(minimumFraction, '0');
  const integer = whole.replace(/\B(?=(\d{3})+(?!\d))/g, '.');
  return digits ? `${integer},${digits}` : integer;
}

function currencySymbol(currency: string): string {
  return currency === 'EUR' ? '€' : currency;
}

/**
 * Unico formato degli importi: almeno due decimali, separatori italiani. Gli importi del server (stringhe decimali) sono
 * mostrati esatti; i valori calcolati per il grafico (numeri, per esempio la media) sono arrotondati a quattro decimali.
 */
export function price(value: string | number, currency: string): string {
  const text = typeof value === 'number' ? value.toFixed(4) : value;
  return `${decimal(text, 2)} ${currencySymbol(currency)}`;
}

export function signedPrice(value: number, currency: string): string {
  const text = price(Math.abs(value), currency);
  return value > 0 ? `+${text}` : value < 0 ? `−${text}` : text;
}

export function percent(value: number): string {
  const text = decimal(Math.abs(value).toFixed(1), 1);
  return `${value > 0 ? '+' : value < 0 ? '−' : ''}${text} %`;
}

/** Unico formato delle date: `AAAA-MM-GG` (anche con orario) come `GG/MM/AAAA`, senza passare dal fuso orario. */
export function day(value: string | null | undefined): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  return match ? `${match[3]}/${match[2]}/${match[1]}` : value ?? '';
}

export function storeLabel(store: { address: string | null; city: string | null; storeCode: string | null }): string {
  return [store.address, store.city].filter(Boolean).join(', ') || store.storeCode || 'Punto vendita';
}

const units: Record<string, string> = {
  NetMass: 'kg netto', DrainedMass: 'kg sgocciolato', Volume: 'l', Item: 'pezzo', Pack: 'confezione',
};

export function basisUnit(basis: string): string {
  return units[basis] ?? basis;
}

export function historicFormat(netQuantity: string | null, netUnit: string | null, drainedQuantity: string | null,
  drainedUnit: string | null, packCount: string | number | null, perPieceQuantity: string | null, perPieceUnit: string | null): string {
  const net = netQuantity && netUnit ? `${decimal(netQuantity)} ${netUnit}` : '';
  const drained = drainedQuantity && drainedUnit ? `${decimal(drainedQuantity)} ${drainedUnit} sgocciolati` : '';
  const pack = packCount && perPieceQuantity && perPieceUnit ? `${packCount} × ${decimal(perPieceQuantity)} ${perPieceUnit}`
    : Number(packCount) > 1 ? `${packCount} pezzi` : '';
  return [net, drained, pack].filter(Boolean).join(' · ');
}
