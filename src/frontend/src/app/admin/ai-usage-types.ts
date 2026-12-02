// The usage endpoints are exported without a typed response schema (OpenAPI says `unknown`),
// so the shapes below mirror docs/handoffs/20261202-OR03-OR06-ledger.md. Decimals are JSON numbers.
export interface BudgetStatus {
  enabled: boolean;
  limitUsd: number | null;
  warnPercent: number | null;
  version: number;
  monthSpentUsd: number | null;
  state: 'disabled' | 'ok' | 'warning' | 'exceeded' | string;
}

export interface UsageSummary {
  from: string;
  to: string;
  timezone: string;
  includesFake: boolean;
  knownCostUsd: number | null;
  calls: number;
  succeededCalls: number;
  failedCalls: number;
  notDispatchedCalls: number;
  pendingCalls: number;
  unknownCostCalls: number;
  callsWithoutTokens: number;
  inputTokens: number | null;
  outputTokens: number | null;
  cachedTokens: number | null;
  reasoningTokens: number | null;
  avgLatencyMs: number | null;
  p50LatencyMs: number | null;
  p95LatencyMs: number | null;
  receiptJobs: number;
  avgKnownCostPerReceiptJobUsd: number | null;
  nutritionJobs: number;
  avgKnownCostPerNutritionJobUsd: number | null;
  budget: BudgetStatus | null;
}

export interface ModelRow {
  provider: string;
  model: string;
  requestedModel: string | null;
  calls: number;
  succeeded: number;
  errors: number;
  unknownCostCalls: number;
  inputTokens: number | null;
  outputTokens: number | null;
  knownCostUsd: number | null;
  avgKnownCostUsd: number | null;
}

export interface SpecialistRow {
  specialist: string;
  calls: number;
  succeeded: number;
  errors: number;
  unknownCostCalls: number;
  inputTokens: number | null;
  outputTokens: number | null;
  knownCostUsd: number | null;
  avgKnownCostUsd: number | null;
}

export interface DayRow {
  day: string;
  calls: number;
  succeeded: number;
  failed: number;
  unknownCostCalls: number;
  inputTokens: number | null;
  outputTokens: number | null;
  knownCostUsd: number | null;
}

export interface CallRow {
  id: string;
  operationKind: string;
  specialist: string;
  provider: string;
  requestedModel: string | null;
  actualModel: string | null;
  inputTokens: number | null;
  outputTokens: number | null;
  costUsd: number | null;
  costStatus: string;
  providerOutcome: string;
  validationOutcome: string | null;
  errorCode: string | null;
  startedAt: string;
  latencyMs: number | null;
}

export interface CallsPage {
  items: CallRow[];
  nextCursor: string | null;
}
