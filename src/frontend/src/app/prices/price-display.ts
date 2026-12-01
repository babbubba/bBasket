export function decimal(value: string, minimumFraction = 0): string {
  const [whole = '', fraction = ''] = value.split('.');
  const digits = fraction.replace(/0+$/, '').padEnd(minimumFraction, '0');
  const integer = whole.replace(/\B(?=(\d{3})+(?!\d))/g, '.');
  return digits ? `${integer},${digits}` : integer;
}

export function price(value: string, currency: string): string {
  return `${decimal(value, 2)} ${currency === 'EUR' ? '€' : currency}`;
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
