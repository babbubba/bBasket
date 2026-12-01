import type { ReceiptAnomaly, ReceiptLineView, ReceiptProductProposal, ReceiptReviewDetails } from '../api/generated/types.gen';

/** Accessori tipizzati sui campi X3 del client generato (tutti opzionali: backend più vecchi li omettono). */
export const lineExtras = (line: ReceiptLineView | null | undefined): Partial<ReceiptLineView> => line ?? {};
export const anomalyExtras = (anomaly: ReceiptAnomaly): Pick<ReceiptAnomaly, 'status' | 'lineIdentityId'> => anomaly;
export const reviewExtras = (review: ReceiptReviewDetails | null | undefined): Pick<ReceiptReviewDetails, 'activeWarnings'> => review ?? {};
// Variante proposta dal ProductResolver (product-resolve-v4, campo variantHint).
export const proposalExtras = (proposal: ReceiptProductProposal | null | undefined): { variant?: string | null } =>
  ({ variant: proposal?.variantHint ?? null });

const resolvedStatuses = new Set(['ResolvedManual', 'ResolvedAuto']);
export const isResolvedAnomaly = (anomaly: ReceiptAnomaly): boolean => resolvedStatuses.has(anomaly.status ?? '');

export const nameSourceLabels: Record<string, string> = {
  Manual: 'Corretto manualmente', Catalog: 'Da catalogo', Ai: 'Suggerito dall’AI', Printed: 'Da testo stampato',
};

export const proposalStatusLabels: Record<string, string> = {
  Draft: 'Proposta salvata in bozza', Submitted: 'Inviata / In attesa di approvazione', Approved: 'Approvata',
  Rejected: 'Rifiutata', Withdrawn: 'Ritirata', Conflicting: 'In conflitto',
};
