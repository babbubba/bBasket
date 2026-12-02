// Pure helpers of the OR08 live smoke: text/box/nutrition accuracy against synthetic truth, cost comparison and spend caps.
// No I/O and no network, so they are covered by metrics.test.mjs (node --test) without any paid call.

export const normalizeText = value => String(value ?? '').replace(/ /gu, ' ').replace(/\s+/gu, ' ').trim();

export function levenshtein(a, b) {
  if (a === b) return 0;
  if (!a.length) return b.length;
  if (!b.length) return a.length;
  let previous = Array.from({ length: b.length + 1 }, (_, index) => index);
  for (let i = 1; i <= a.length; i++) {
    const row = [i];
    for (let j = 1; j <= b.length; j++) {
      row[j] = Math.min(previous[j] + 1, row[j - 1] + 1, previous[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
    }
    previous = row;
  }
  return previous[b.length];
}

export function similarity(a, b) {
  const left = normalizeText(a);
  const right = normalizeText(b);
  const longest = Math.max(left.length, right.length);
  return longest === 0 ? 1 : 1 - levenshtein(left, right) / longest;
}

export function iou(a, b) {
  if (!a || !b) return 0;
  const width = Math.max(0, Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x));
  const height = Math.max(0, Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y));
  const area = width * height;
  const union = a.width * a.height + b.width * b.height - area;
  return union > 0 ? area / union : 0;
}

const round = (value, digits = 4) => Number(value.toFixed(digits));

/**
 * Transcription and box accuracy. truthRows: [{text, box, printedAmount?}] (box = {x,y,width,height} in 0..1);
 * fragments: [{text, box|null}]. Each fragment answers at most one truth row; a row with no fragment above 0.5 counts as missing.
 */
export function compareTranscription(truthRows, fragments) {
  const used = new Set();
  const perRow = truthRows.map((row, index) => {
    let best = -1;
    let bestScore = 0;
    fragments.forEach((fragment, candidate) => {
      if (used.has(candidate)) return;
      const score = similarity(row.text, fragment.text);
      if (score > bestScore) { best = candidate; bestScore = score; }
    });
    if (best < 0 || bestScore < 0.5) return { index, matched: false, similarity: 0, iou: 0, amountPreserved: row.printedAmount ? false : null };
    used.add(best);
    const fragment = fragments[best];
    return {
      index, matched: true, similarity: round(bestScore), exact: normalizeText(row.text) === normalizeText(fragment.text),
      iou: round(iou(row.box, fragment.box)),
      amountPreserved: row.printedAmount ? normalizeText(fragment.text).includes(row.printedAmount) : null,
    };
  });
  const matched = perRow.filter(row => row.matched);
  const amounts = perRow.filter(row => row.amountPreserved !== null);
  return {
    truthRows: truthRows.length,
    fragments: fragments.length,
    matched: matched.length,
    exact: matched.filter(row => row.exact).length,
    exactRate: round(matched.filter(row => row.exact).length / Math.max(1, truthRows.length)),
    meanSimilarity: round(matched.reduce((sum, row) => sum + row.similarity, 0) / Math.max(1, truthRows.length)),
    amountsPreserved: amounts.filter(row => row.amountPreserved).length,
    amountsExpected: amounts.length,
    iou50: matched.filter(row => row.iou >= 0.5).length,
    iou75: matched.filter(row => row.iou >= 0.75).length,
    extraFragments: fragments.length - used.size,
    missingRows: perRow.filter(row => !row.matched).map(row => row.index),
  };
}

const toNumber = value => {
  if (value === null || value === undefined || value === '') return null;
  const parsed = Number(String(value).replace(',', '.'));
  return Number.isFinite(parsed) ? parsed : null;
};

/** Interpretation accuracy of the receipt draft (header facts and printed amounts) against the synthetic truth. */
export function compareReceiptDraft(truth, draft) {
  const header = draft?.header ?? {};
  const lines = (draft?.lines ?? []).map(line => toNumber(line.lineAmount)).filter(amount => amount !== null);
  const pool = [...lines];
  const take = amount => {
    const index = pool.findIndex(candidate => Math.abs(candidate - amount) < 0.005);
    if (index < 0) return false;
    pool.splice(index, 1);
    return true;
  };
  const expected = truth.items.map(item => toNumber(item.amount)).concat(truth.discounts.map(item => toNumber(item.amount)));
  const found = expected.filter(take).length;
  const headerChecks = {
    merchant: normalizeText(header.merchantName).toUpperCase().includes(truth.header.merchant.toUpperCase()),
    date: header.purchaseDate === truth.header.date,
    total: toNumber(header.declaredTotal) !== null && Math.abs(toNumber(header.declaredTotal) - toNumber(truth.header.total)) < 0.005,
    currency: (header.currency ?? '').toUpperCase() === truth.header.currency,
    number: normalizeText(header.receiptNumber).includes(truth.header.number),
  };
  return {
    header: headerChecks,
    headerCorrect: Object.values(headerChecks).filter(Boolean).length,
    headerExpected: Object.keys(headerChecks).length,
    amountsExpected: expected.length,
    amountsFound: found,
    surplusLines: pool.length,
  };
}

/** Nutrition accuracy: per nutrient, was a value read for the 100 g basis and does it equal the printed one. */
export function compareNutrition(truth, draft) {
  const bases = draft?.bases ?? [];
  const basis = bases.find(item => /100/u.test(`${item.kind ?? ''} ${item.label ?? ''}`) || Number(item.baseQuantity) === 100) ?? bases[0];
  const values = new Map((basis?.values ?? []).map(item => [item.nutrient, item]));
  const perNutrient = Object.entries(truth.per100g).map(([nutrient, expected]) => {
    const read = values.get(nutrient);
    const value = toNumber(read?.value);
    return { nutrient, found: read !== undefined, equal: value !== null && Math.abs(value - expected) <= 0.051, unit: read?.unit ?? null };
  });
  return {
    basisKind: basis?.kind ?? null,
    baseQuantity: basis?.baseQuantity ?? null,
    nutrientsExpected: perNutrient.length,
    nutrientsFound: perNutrient.filter(row => row.found).length,
    nutrientsCorrect: perNutrient.filter(row => row.equal).length,
    wrong: perNutrient.filter(row => row.found && !row.equal).map(row => row.nutrient),
    missing: perNutrient.filter(row => !row.found).map(row => row.nutrient),
  };
}

const num = value => (value === null || value === undefined ? null : Number(value));

/**
 * Local usage.cost (ledger) against GET /generation (reconciledCostUsd) and against the key consumption delta (GET /key).
 * rows: ledger calls of OpenRouter. A verdict is INCONCLUSIVE when the other side is unavailable, never PASS.
 */
export function compareCosts(rows, keyDeltaUsd, tolerance = 1e-8) {
  const cloud = rows.filter(row => row.provider === 'OpenRouter' && row.providerOutcome !== 'NotDispatched');
  const known = cloud.filter(row => num(row.costUsd) !== null);
  const ledgerUsd = known.reduce((sum, row) => sum + num(row.costUsd), 0);
  const withGeneration = cloud.filter(row => row.externalGenerationId);
  const reconciled = withGeneration.filter(row => num(row.reconciledCostUsd) !== null);
  const differing = reconciled.filter(row => row.costStatus === 'Reported' && Math.abs(num(row.reconciledCostUsd) - num(row.costUsd)) > tolerance);
  const generationUsd = reconciled.reduce((sum, row) => sum + num(row.reconciledCostUsd), 0);
  const generation = withGeneration.length === 0 ? 'INCONCLUSIVE'
    : reconciled.length < withGeneration.length ? 'INCONCLUSIVE'
      : differing.length > 0 ? 'FAIL' : 'PASS';
  const keyTolerance = Math.max(1e-6, ledgerUsd * 0.01);
  const key = keyDeltaUsd === null || keyDeltaUsd === undefined ? 'INCONCLUSIVE'
    : Math.abs(keyDeltaUsd - ledgerUsd) <= keyTolerance ? 'PASS' : 'FAIL';
  return {
    cloudCalls: cloud.length,
    knownCostCalls: known.length,
    unknownCostCalls: cloud.length - known.length,
    ledgerUsd: round(ledgerUsd, 12),
    generationUsd: round(generationUsd, 12),
    generationChecked: reconciled.length,
    generationExpected: withGeneration.length,
    generationDifferences: differing.map(row => ({ id: row.id, specialist: row.specialist, ledgerUsd: num(row.costUsd), generationUsd: num(row.reconciledCostUsd) })),
    keyDeltaUsd: keyDeltaUsd ?? null,
    keyToleranceUsd: round(keyTolerance, 12),
    verdicts: { ledgerVsGeneration: generation, ledgerVsKey: key },
  };
}

/**
 * Spend caps. spendUsd is the best known amount (max of ledger and key delta, or a pessimistic estimate when neither is known).
 * Called BEFORE every step that can bill and again after it; false means abort the run.
 */
export function capDecision({ calls, maxCalls, spendUsd, maxSpendUsd, nextCalls = 0, avgCostPerCallUsd = 0 }) {
  if (calls > maxCalls) return { ok: false, reason: `calls ${calls} exceed MaxCalls ${maxCalls}` };
  if (calls + nextCalls > maxCalls) return { ok: false, reason: `next step (${nextCalls} calls) would exceed MaxCalls ${maxCalls} (used ${calls})` };
  if (spendUsd > maxSpendUsd) return { ok: false, reason: `spend ${spendUsd} exceeds MaxSpendUsd ${maxSpendUsd}` };
  const projected = spendUsd + avgCostPerCallUsd * nextCalls;
  if (projected > maxSpendUsd) return { ok: false, reason: `projected spend ${round(projected, 8)} would exceed MaxSpendUsd ${maxSpendUsd}` };
  return { ok: true, reason: null };
}

export function percentile(values, p) {
  const sorted = values.filter(value => Number.isFinite(value)).sort((a, b) => a - b);
  if (!sorted.length) return null;
  return sorted[Math.min(sorted.length - 1, Math.max(0, Math.ceil(p * sorted.length) - 1))];
}
