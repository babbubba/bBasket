import type { ReceiptAnomaly, ReceiptLineView, ReceiptProductProposal, ReceiptReviewDetails } from '../api/generated/types.gen';
import type { ReceiptClient } from './receipt-client';

/**
 * Campi X3 letti in modo tollerante: il client generato li espone dopo la rigenerazione del contratto; finché mancano (o se
 * il backend è più vecchio) restano assenti e la UI ricade sul comportamento precedente. Nessun tipo è aggiunto al codice generato.
 */
export interface LineExtras {
  printedDescription?: string | null;
  displayName?: string | null;
  nameSource?: string | null;
  descriptionEdited?: boolean | null;
  occurrenceKey?: string | null;
  proposalId?: string | null;
  proposalBundleId?: string | null;
  proposalStatus?: string | null;
}

export interface AnomalyExtras {
  status?: string | null;
  lineIdentityId?: string | null;
}

export interface ReviewExtras { activeWarnings?: string[] | null; }
export interface ProposalExtras { variant?: string | null; }

export const lineExtras = (line: ReceiptLineView | null | undefined): LineExtras => (line ?? {}) as LineExtras;
export const anomalyExtras = (anomaly: ReceiptAnomaly): AnomalyExtras => anomaly as AnomalyExtras;
export const reviewExtras = (review: ReceiptReviewDetails | null | undefined): ReviewExtras => (review ?? {}) as ReviewExtras;
export const proposalExtras = (proposal: ReceiptProductProposal | null | undefined): ProposalExtras => (proposal ?? {}) as ProposalExtras;

const resolvedStatuses = new Set(['ResolvedManual', 'ResolvedAuto']);
export const isResolvedAnomaly = (anomaly: ReceiptAnomaly): boolean => resolvedStatuses.has(anomalyExtras(anomaly).status ?? '');

export const nameSourceLabels: Record<string, string> = {
  Manual: 'Corretto manualmente', Catalog: 'Da catalogo', Ai: 'Suggerito dall’AI', Printed: 'Da testo stampato',
};

export const proposalStatusLabels: Record<string, string> = {
  Draft: 'Proposta salvata in bozza', Submitted: 'Inviata / In attesa di approvazione', Approved: 'Approvata',
  Rejected: 'Rifiutata', Withdrawn: 'Ritirata', Conflicting: 'In conflitto',
};

type RecomputeResponses = { 202: { jobId: string | null } };

/**
 * POST …/resolution/recompute (If-Match + Idempotency-Key): solo risoluzione prodotti, nessuna nuova estrazione.
 * Usa il client condiviso finché la rigenerazione non espone l'operazione nell'SDK.
 */
export function recomputeResolution(options: ReturnType<ReceiptClient['options']>, path: { receiptId: string; draftId: string },
  headers: Record<string, string>, lineIdentityIds: string[] | null) {
  return options.client.post<RecomputeResponses, unknown, false>({
    url: '/api/v1/receipts/{receiptId}/drafts/{draftId}/resolution/recompute',
    path, signal: options.signal, body: { lineIdentityIds },
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}
