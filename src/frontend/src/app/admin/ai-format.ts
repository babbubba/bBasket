export const TIME_ZONE = 'Europe/Rome';

export function toNumber(value: unknown): number | null {
  if (value === null || value === undefined || value === '') return null;
  const parsed = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(parsed) ? parsed : null;
}

/** Null/undefined is "N/D" (unknown), never zero. Zero is a real, known amount. */
export function usd(value: unknown, maxDecimals = 6): string {
  const amount = toNumber(value);
  if (amount === null) return 'N/D';
  const fixed = amount.toFixed(maxDecimals);
  const trimmed = fixed.includes('.') ? fixed.replace(/0+$/, '') : fixed;
  const [whole, fraction = ''] = trimmed.split('.');
  return `$${whole}.${fraction.padEnd(2, '0')}`;
}

export function count(value: unknown): string {
  const amount = toNumber(value);
  return amount === null ? 'N/D' : amount.toLocaleString('it-IT');
}

export function millis(value: unknown): string {
  const amount = toNumber(value);
  return amount === null ? 'N/D' : `${Math.round(amount).toLocaleString('it-IT')} ms`;
}

export function dateTime(value: string | null | undefined): string {
  if (!value) return 'N/D';
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? 'N/D' : date.toLocaleString('it-IT', { timeZone: TIME_ZONE });
}

export function localToday(now = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: TIME_ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

export function addDays(day: string, days: number): string {
  const date = new Date(`${day}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}
