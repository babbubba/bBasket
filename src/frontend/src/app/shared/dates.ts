/**
 * Unico formato delle date di acquisto e dei periodi: `AAAA-MM-GG` (anche con orario) come `GG/MM/AAAA`, senza passare dal
 * fuso orario del dispositivo (una data senza ora non deve slittare al giorno prima).
 */
export function day(value: string | null | undefined): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value ?? '');
  return match ? `${match[3]}/${match[2]}/${match[1]}` : value ?? '';
}
