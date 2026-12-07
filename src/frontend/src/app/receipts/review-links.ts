import type { ExtractionView } from '../api/generated/types.gen';

/**
 * Visual link between an article and a printed discount or quantity detail (contract B, `review.lineLinks`). Evidence only:
 * amounts, ledger and anomalies never depend on it. Emitted by the server only for deterministic, unambiguous cases.
 */
export interface LineLink {
  lineIdentityId: string;
  /** Draft line of the linked row (e.g. the discount), null when it is printed text only. */
  linkedLineIdentityId: string | null;
  fragmentIds: string[];
  kind: 'Discount' | 'QuantityDetail';
}

const linkKinds: ReadonlySet<string> = new Set(['Discount', 'QuantityDetail']);
const isText = (value: unknown): value is string => typeof value === 'string' && value.length > 0;

/**
 * `lineLinks` is not in the generated client of every build: read it tolerantly, like `boxQuality`. Missing, malformed or
 * unknown entries mean no link (never a guessed one).
 */
export function readLineLinks(review: ExtractionView['review'] | null | undefined): LineLink[] {
  const value = (review as { lineLinks?: unknown } | null | undefined)?.lineLinks;
  if (!Array.isArray(value)) return [];
  return value.flatMap((entry: unknown): LineLink[] => {
    if (!entry || typeof entry !== 'object') return [];
    const item = entry as Record<string, unknown>;
    const linked = item['linkedLineIdentityId'];
    const fragments = item['fragmentIds'];
    const kind = item['kind'];
    if (!isText(item['lineIdentityId']) || !(linked === null || linked === undefined || isText(linked))
      || !Array.isArray(fragments) || !fragments.every(isText) || !isText(kind) || !linkKinds.has(kind)) return [];
    return [{ lineIdentityId: item['lineIdentityId'], linkedLineIdentityId: linked ?? null, fragmentIds: [...fragments],
      kind: kind as LineLink['kind'] }];
  });
}
