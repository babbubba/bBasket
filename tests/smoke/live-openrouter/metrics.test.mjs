// No network, no spend: node --test tests/smoke/live-openrouter
import assert from 'node:assert/strict';
import test from 'node:test';
import { capDecision, compareCosts, compareNutrition, compareReceiptDraft, compareTranscription, iou, similarity } from './metrics.mjs';
import { LABEL_TRUTH, RECEIPT_TRUTH } from './synthetic-fixtures.mjs';

const box = (x, y, width, height) => ({ x, y, width, height });

test('similarity and iou', () => {
  assert.equal(similarity('LATTE  1L', 'LATTE 1L'), 1);
  assert.ok(similarity('LATTE 1,29', 'LATTE 1.29') > 0.85);
  assert.equal(iou(box(0, 0, 1, 1), box(0, 0, 1, 1)), 1);
  assert.equal(iou(box(0, 0, 0.1, 0.1), box(0.5, 0.5, 0.1, 0.1)), 0);
  assert.equal(iou(null, box(0, 0, 1, 1)), 0);
});

test('transcription: exact rows, a corrupted amount, a missing row and a shifted box are told apart', () => {
  const truth = [
    { text: 'LATTE 1L   1,29', printedAmount: '1,29', box: box(0.1, 0.1, 0.8, 0.05) },
    { text: 'PANE       2,40', printedAmount: '2,40', box: box(0.1, 0.2, 0.8, 0.05) },
    { text: 'TOTALE     3,69', printedAmount: '3,69', box: box(0.1, 0.3, 0.8, 0.05) },
  ];
  const result = compareTranscription(truth, [
    { text: 'LATTE 1L 1,29', box: box(0.1, 0.1, 0.8, 0.05) },
    { text: 'PANE 2,49', box: box(0.1, 0.24, 0.8, 0.05) },
    { text: 'rumore', box: null },
  ]);
  assert.equal(result.truthRows, 3);
  assert.equal(result.matched, 2);
  assert.equal(result.exact, 1);
  assert.deepEqual(result.missingRows, [2]);
  assert.equal(result.amountsPreserved, 1);
  assert.equal(result.amountsExpected, 3);
  assert.equal(result.iou50, 1);
  assert.equal(result.extraFragments, 1);
});

test('receipt draft: header facts and printed amounts including the discount', () => {
  const good = compareReceiptDraft(RECEIPT_TRUTH, {
    header: { merchantName: 'Supermercato Prova SRL', purchaseDate: '2026-11-12', declaredTotal: '6.55', currency: 'EUR', receiptNumber: '0042-0123' },
    lines: [{ lineAmount: '1.29' }, { lineAmount: '2.40' }, { lineAmount: '1.96' }, { lineAmount: '1.10' }, { lineAmount: '-0.20' }],
  });
  assert.deepEqual([good.headerCorrect, good.amountsFound, good.amountsExpected, good.surplusLines], [5, 5, 5, 0]);
  const bad = compareReceiptDraft(RECEIPT_TRUTH, { header: { merchantName: 'Altro', declaredTotal: '6.50' }, lines: [{ lineAmount: '1.29' }, { lineAmount: '9.99' }] });
  assert.deepEqual([bad.headerCorrect, bad.amountsFound, bad.surplusLines], [0, 1, 1]);
});

test('nutrition: found, correct, wrong and missing nutrients on the 100 g basis', () => {
  const values = Object.entries(LABEL_TRUTH.per100g).map(([nutrient, value]) => ({ nutrient, value, unit: 'g' }));
  const perfect = compareNutrition(LABEL_TRUTH, { bases: [{ kind: 'Per100g', baseQuantity: 100, values }] });
  assert.deepEqual([perfect.nutrientsExpected, perfect.nutrientsFound, perfect.nutrientsCorrect], [9, 9, 9]);
  const flawed = compareNutrition(LABEL_TRUTH, { bases: [{ kind: 'Per100g', baseQuantity: 100, values: values.filter(v => v.nutrient !== 'salt').map(v => v.nutrient === 'fat' ? { ...v, value: 21 } : v) }] });
  assert.deepEqual([flawed.nutrientsFound, flawed.nutrientsCorrect, flawed.wrong, flawed.missing], [8, 7, ['fat'], ['salt']]);
  assert.equal(compareNutrition(LABEL_TRUTH, { bases: [] }).nutrientsFound, 0);
});

const row = (over = {}) => ({ id: 'r', provider: 'OpenRouter', providerOutcome: 'Succeeded', specialist: 'ReceiptExtractor', costUsd: 0.001, costStatus: 'Reported',
  externalGenerationId: 'gen-1', reconciledCostUsd: 0.001, ...over });

test('costs: ledger against /generation and against the key delta, never PASS without the other side', () => {
  const same = compareCosts([row(), row({ id: 'b', externalGenerationId: 'gen-2', costUsd: 0.002, reconciledCostUsd: 0.002 })], 0.003);
  assert.deepEqual([same.verdicts.ledgerVsGeneration, same.verdicts.ledgerVsKey, same.ledgerUsd], ['PASS', 'PASS', 0.003]);
  const differing = compareCosts([row({ reconciledCostUsd: 0.0015 })], 0.001);
  assert.equal(differing.verdicts.ledgerVsGeneration, 'FAIL');
  assert.equal(differing.generationDifferences.length, 1);
  assert.equal(compareCosts([row({ reconciledCostUsd: null })], 0.001).verdicts.ledgerVsGeneration, 'INCONCLUSIVE');
  assert.equal(compareCosts([row()], null).verdicts.ledgerVsKey, 'INCONCLUSIVE');
  assert.equal(compareCosts([row()], 0.05).verdicts.ledgerVsKey, 'FAIL');
  const unknown = compareCosts([row(), row({ id: 'c', costUsd: null, costStatus: 'Unknown', externalGenerationId: null })], 0.001);
  assert.equal(unknown.unknownCostCalls, 1);
  const local = compareCosts([row({ provider: 'Sparky', costUsd: null })], 0);
  assert.equal(local.cloudCalls, 0);
});

test('caps: calls and spend are refused before and after a step, including the projection', () => {
  const base = { maxCalls: 10, maxSpendUsd: 0.5 };
  assert.equal(capDecision({ ...base, calls: 4, spendUsd: 0.1, nextCalls: 6 }).ok, true);
  assert.match(capDecision({ ...base, calls: 5, spendUsd: 0.1, nextCalls: 6 }).reason, /MaxCalls/);
  assert.match(capDecision({ ...base, calls: 11, spendUsd: 0 }).reason, /MaxCalls/);
  assert.match(capDecision({ ...base, calls: 1, spendUsd: 0.51 }).reason, /MaxSpendUsd/);
  assert.match(capDecision({ ...base, calls: 3, spendUsd: 0.4, nextCalls: 3, avgCostPerCallUsd: 0.05 }).reason, /projected/);
  assert.equal(capDecision({ ...base, calls: 3, spendUsd: 0.5, nextCalls: 0 }).ok, true);
});
