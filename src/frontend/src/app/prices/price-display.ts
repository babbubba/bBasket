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
 * Importi pagati o stampati (netto di riga, totali, prezzo unitario registrato): stringhe decimali del server mostrate esatte,
 * con almeno due decimali e separatori italiani. Per i prezzi normalizzati usare {@link normalizedPrice}.
 */
export function price(value: string, currency: string): string {
  return `${decimal(value, 2)} ${currencySymbol(currency)}`;
}

const normalizedFormat = new Intl.NumberFormat('it-IT', {
  minimumFractionDigits: 2, maximumFractionDigits: 2, useGrouping: 'always', roundingMode: 'halfExpand',
});

function decimalLiteral(value: string): value is `${number}` {
  return /^-?\d+(?:\.\d+)?$/.test(value);
}

/**
 * Prezzi normalizzati e unitari derivati (€/kg, €/l, €/pezzo, €/confezione, per unità di vendita, valori del grafico):
 * arrotondati a due decimali SOLO in visualizzazione, metà per eccesso come `Intl`, sul valore decimale esatto del server
 * (la stringa non passa da un numero binario). Il valore non viene mai ricalcolato dal client.
 */
export function normalizedPrice(value: string | number, currency: string): string {
  const text = typeof value === 'number' || decimalLiteral(value) ? normalizedFormat.format(value) : value;
  return `${text} ${currencySymbol(currency)}`;
}

export function signedPrice(value: number, currency: string): string {
  const text = normalizedPrice(Math.abs(value), currency);
  return value > 0 ? `+${text}` : value < 0 ? `−${text}` : text;
}

export function percent(value: number): string {
  const text = decimal(Math.abs(value).toFixed(1), 1);
  return `${value > 0 ? '+' : value < 0 ? '−' : ''}${text} %`;
}

const units: Record<string, string> = {
  NetMass: 'kg netto', DrainedMass: 'kg sgocciolato', Volume: 'l', Item: 'pezzo', Pack: 'confezione',
};

export function basisUnit(basis: string): string {
  return units[basis] ?? basis;
}

/** Unità di vendita canoniche (sinonimi riconosciuti dal server in `PriceUnitParser`) con le forme italiane. */
const saleUnits: Readonly<Record<string, { one: string; many: string }>> = {
  g: { one: 'g', many: 'g' }, kg: { one: 'kg', many: 'kg' }, ml: { one: 'ml', many: 'ml' }, cl: { one: 'cl', many: 'cl' },
  l: { one: 'l', many: 'l' }, piece: { one: 'pezzo', many: 'pezzi' },
};
const saleUnitAliases: Readonly<Record<string, string>> = {
  g: 'g', gr: 'g', gram: 'g', grams: 'g', grammi: 'g',
  kg: 'kg', kilo: 'kg', kilogram: 'kg', kilograms: 'kg', chilo: 'kg', chilogrammi: 'kg',
  ml: 'ml', milliliter: 'ml', millilitri: 'ml', cl: 'cl', centiliter: 'cl', centilitri: 'cl',
  l: 'l', lt: 'l', liter: 'l', litre: 'l', litri: 'l', litro: 'l',
  pz: 'piece', pc: 'piece', pcs: 'piece', piece: 'piece', pieces: 'piece', pezzo: 'piece', pezzi: 'piece', n: 'piece', nr: 'piece',
  unit: 'piece', unita: 'piece',
};

/**
 * Unità di vendita in italiano, concordata con la quantità (1 pezzo, 2 pezzi); senza quantità la forma singolare («per pezzo»).
 * Un'unità non riconosciuta resta come stampata sullo scontrino (è testo del documento, non un codice).
 */
export function saleUnitLabel(unit: string | null | undefined, quantity?: string | null): string {
  const text = unit?.trim() ?? '';
  const canonical = saleUnitAliases[text.toLowerCase()];
  const forms = canonical ? saleUnits[canonical] : undefined;
  if (!forms) return text;
  return quantity == null || Number(quantity) === 1 ? forms.one : forms.many;
}

export function historicFormat(netQuantity: string | null, netUnit: string | null, drainedQuantity: string | null,
  drainedUnit: string | null, packCount: string | number | null, perPieceQuantity: string | null, perPieceUnit: string | null): string {
  const net = netQuantity && netUnit ? `${decimal(netQuantity)} ${netUnit}` : '';
  const drained = drainedQuantity && drainedUnit ? `${decimal(drainedQuantity)} ${drainedUnit} sgocciolati` : '';
  const pack = packCount && perPieceQuantity && perPieceUnit ? `${packCount} × ${decimal(perPieceQuantity)} ${perPieceUnit}`
    : Number(packCount) > 1 ? `${packCount} pezzi` : '';
  return [net, drained, pack].filter(Boolean).join(' · ');
}
