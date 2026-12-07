import { Component, computed, inject, signal } from '@angular/core';
import {
  getApiV1AdminAiUsageBudget, getApiV1AdminAiUsageByModel, getApiV1AdminAiUsageBySpecialist,
  getApiV1AdminAiUsageCalls, getApiV1AdminAiUsageSummary, getApiV1AdminAiUsageTimeseries,
  putApiV1AdminAiUsageBudget,
} from '../api/generated/sdk.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { AiAdminTabs } from './ai-admin-tabs';
import { addDays, count, dateTime, localToday, millis, TIME_ZONE, toNumber, usd } from './ai-format';
import { failureLabel, reasoningCodeLabel } from './ai-reasoning';
import type {
  BudgetDto, CallDto, CallsPage, DayRow, GetApiV1AdminAiUsageCallsData, ModelRow, SpecialistRow, SummaryDto,
} from '../api/generated/types.gen';

type Period = 'today' | '7d' | '30d' | 'month' | 'custom';
type Section = 'summary' | 'byModel' | 'bySpecialist' | 'series' | 'calls' | 'budget';
type Query = NonNullable<GetApiV1AdminAiUsageCallsData['query']>;

const SPECIALISTS = ['ReceiptExtractor', 'ProductResolver', 'MerchandiseClassifier', 'NutritionExtractor', 'ReceiptTranscriber'];
const PROVIDERS = ['OpenRouter', 'Sparky', 'Fake'];
const COST_STATUSES: [string, string][] = [
  ['Reported', 'Riportato'], ['Reconciled', 'Riconciliato'], ['Unknown', 'Sconosciuto'], ['Pending', 'In attesa'], ['NotApplicable', 'Non applicabile (locale)'],
];
const MAX_DAYS = 366;

function explainUsage(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  switch (error.code) {
    case 'range_too_large': return 'Intervallo troppo ampio: massimo 366 giorni.';
    case 'invalid_range': return 'Intervallo non valido: la data iniziale deve precedere quella finale.';
    case 'budget_version_mismatch': return 'Il budget è stato modificato da qualcun altro. Ho ricaricato i valori: ricontrolla e salva di nuovo.';
    case 'invalid_budget': return 'Budget non valido: controlla limite e soglia di avviso.';
  }
  switch (error.status) {
    case 400: return 'Filtri non validi. Controlla i valori e riprova.';
    case 401: return 'Sessione scaduta. Accedi di nuovo.';
    case 403: return 'Non hai i permessi per consultare i consumi AI.';
    case 412: return 'Il budget è stato modificato da qualcun altro. Ho ricaricato i valori: ricontrolla e salva di nuovo.';
    case 428: return 'Ricarica la pagina prima di salvare.';
    case 503: return 'Servizio temporaneamente non disponibile. Puoi riprovare.';
    default: return 'Operazione non riuscita. Puoi riprovare.';
  }
}

@Component({
  selector: 'basket-ai-usage',
  imports: [EmptyState, PageHeader, AiAdminTabs],
  providers: [ApiClient],
  templateUrl: './ai-usage.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-usage.css'],
})
export class AiUsage {
  private readonly client = inject(ApiClient);
  private seq = 0;
  private budgetEtag = '';

  protected readonly specialists = SPECIALISTS;
  protected readonly providerList = PROVIDERS;
  protected readonly costStatuses = COST_STATUSES;
  protected readonly periods: [Period, string][] = [
    ['today', 'Oggi'], ['7d', '7 giorni'], ['30d', '30 giorni'], ['month', 'Mese corrente'], ['custom', 'Intervallo'],
  ];

  protected readonly period = signal<Period>('30d');
  protected readonly customFrom = signal(addDays(localToday(), -6));
  protected readonly customTo = signal(localToday());
  protected readonly provider = signal('');
  protected readonly model = signal('');
  protected readonly specialist = signal('');
  protected readonly costStatus = signal('');
  protected readonly includeFake = signal(false);
  protected readonly metric = signal<'cost' | 'calls'>('cost');

  protected readonly summary = signal<SummaryDto | null>(null);
  protected readonly byModel = signal<ModelRow[]>([]);
  protected readonly bySpecialist = signal<SpecialistRow[]>([]);
  protected readonly series = signal<DayRow[]>([]);
  protected readonly calls = signal<CallDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly budget = signal<BudgetDto | null>(null);
  protected readonly errors = signal<Partial<Record<Section, string>>>({});
  protected readonly loading = signal(false);
  protected readonly loadingMore = signal(false);
  protected readonly rangeError = signal('');

  protected readonly budgetEnabled = signal(false);
  protected readonly budgetLimit = signal('');
  protected readonly budgetWarn = signal('80');
  protected readonly budgetSaving = signal(false);
  protected readonly budgetFeedback = signal('');
  protected readonly budgetNotice = signal('');

  protected readonly usd = usd;
  protected readonly count = count;
  protected readonly dateTime = dateTime;
  protected readonly millis = millis;
  protected readonly reasoningLabel = reasoningCodeLabel;
  protected readonly toNumber = toNumber;

  protected readonly maxBar = computed(() => {
    const cost = this.metric() === 'cost';
    return Math.max(0, ...this.series().map(day => toNumber(cost ? day.knownCostUsd : day.calls) ?? 0));
  });

  constructor() { void this.load(); }

  private range(): { from: string; to: string } | null {
    const today = localToday();
    switch (this.period()) {
      case 'today': return { from: today, to: addDays(today, 1) };
      case '7d': return { from: addDays(today, -6), to: addDays(today, 1) };
      case '30d': return { from: addDays(today, -29), to: addDays(today, 1) };
      case 'month': return { from: `${today.slice(0, 8)}01`, to: addDays(today, 1) };
      default: {
        const from = this.customFrom();
        const to = this.customTo();
        if (!from || !to) return null;
        return { from, to: addDays(to, 1) };
      }
    }
  }

  private query(extra: Query = {}): Query | null {
    const range = this.range();
    if (!range) { this.rangeError.set('Indica data iniziale e finale.'); return null; }
    const days = (Date.parse(range.to) - Date.parse(range.from)) / 86_400_000;
    if (days <= 0) { this.rangeError.set('La data iniziale deve precedere quella finale.'); return null; }
    if (days > MAX_DAYS) { this.rangeError.set('Intervallo troppo ampio: massimo 366 giorni.'); return null; }
    this.rangeError.set('');
    return {
      from: range.from, to: range.to, tz: TIME_ZONE,
      provider: this.provider() || undefined, model: this.model().trim() || undefined,
      specialist: this.specialist() || undefined, costStatus: this.costStatus() || undefined,
      includeFake: this.includeFake() ? true : undefined, ...extra,
    };
  }

  private options<T extends object>(query: T) {
    return { ...this.client.options(), query };
  }

  protected setPeriod(period: Period): void {
    this.period.set(period);
    if (period !== 'custom') void this.load();
  }

  protected setCustom(kind: 'from' | 'to', value: string): void {
    (kind === 'from' ? this.customFrom : this.customTo).set(value);
    if (this.customFrom() && this.customTo()) void this.load();
  }

  protected setFilter(target: 'provider' | 'model' | 'specialist' | 'costStatus', value: string): void {
    this[target].set(value);
    void this.load();
  }

  protected setIncludeFake(value: boolean): void {
    this.includeFake.set(value);
    void this.load();
  }

  protected async load(): Promise<void> {
    const query = this.query();
    if (!query) return;
    const run = ++this.seq;
    this.loading.set(true);
    this.errors.set({});
    this.calls.set([]);
    this.nextCursor.set(null);
    const guard = <T>(section: Section, request: Promise<{ data?: unknown; error?: unknown; response?: Response }>,
      apply: (data: T) => void) =>
      this.client.read(request).then(result => { if (run === this.seq) apply(result.data as T); },
        error => { if (run === this.seq) this.errors.update(current => ({ ...current, [section]: explainUsage(error) })); });
    await Promise.all([
      guard<SummaryDto>('summary', getApiV1AdminAiUsageSummary(this.options(query)), data => this.summary.set(data)),
      guard<ModelRow[]>('byModel', getApiV1AdminAiUsageByModel(this.options(query)), data => this.byModel.set(data)),
      guard<SpecialistRow[]>('bySpecialist', getApiV1AdminAiUsageBySpecialist(this.options(query)), data => this.bySpecialist.set(data)),
      guard<DayRow[]>('series', getApiV1AdminAiUsageTimeseries(this.options({ ...query, granularity: 'day' as const })), data => this.series.set(data)),
      guard<CallsPage>('calls', getApiV1AdminAiUsageCalls(this.options({ ...query, limit: 50 })), data => {
        this.calls.set(data.items); this.nextCursor.set(data.nextCursor);
      }),
      this.loadBudget(run),
    ]);
    if (run === this.seq) this.loading.set(false);
  }

  private async loadBudget(run: number): Promise<void> {
    try {
      const result = await this.client.read(getApiV1AdminAiUsageBudget(this.client.options()));
      if (run !== this.seq) return;
      this.applyBudget(result.data as BudgetDto, result.etag);
    } catch (error) {
      if (run === this.seq) this.errors.update(current => ({ ...current, budget: explainUsage(error) }));
    }
  }

  private applyBudget(status: BudgetDto, etag: string): void {
    this.budget.set(status);
    this.budgetEtag = etag;
    this.budgetEnabled.set(status.enabled);
    this.budgetLimit.set(status.limitUsd === null || status.limitUsd === undefined ? '' : String(status.limitUsd));
    this.budgetWarn.set(String(status.warnPercent ?? 80));
  }

  protected async more(): Promise<void> {
    const cursor = this.nextCursor();
    const query = this.query({ limit: 50, cursor: cursor ?? undefined });
    if (!cursor || !query || this.loadingMore()) return;
    const run = this.seq;
    this.loadingMore.set(true);
    try {
      const result = await this.client.read(getApiV1AdminAiUsageCalls(this.options(query)));
      if (run !== this.seq) return;
      const page = result.data as CallsPage;
      this.calls.update(current => [...current, ...page.items]);
      this.nextCursor.set(page.nextCursor);
    } catch (error) {
      this.errors.update(current => ({ ...current, calls: explainUsage(error) }));
    } finally {
      this.loadingMore.set(false);
    }
  }

  protected async saveBudget(): Promise<void> {
    if (this.budgetSaving()) return;
    const limit = this.budgetLimit().trim() === '' ? null : Number(this.budgetLimit().replace(',', '.'));
    const warn = Number(this.budgetWarn());
    this.budgetFeedback.set('');
    this.budgetNotice.set('');
    if ((limit !== null && (!Number.isFinite(limit) || limit < 0)) || (this.budgetEnabled() && limit === null)) {
      this.budgetFeedback.set('Indica un limite mensile in USD valido per attivare il budget.');
      return;
    }
    if (!Number.isFinite(warn) || warn < 1 || warn > 100) {
      this.budgetFeedback.set('La soglia di avviso deve essere tra 1 e 100.');
      return;
    }
    this.budgetSaving.set(true);
    try {
      const { data, etag } = await this.client.mutate(undefined, this.budgetEtag, headers =>
        putApiV1AdminAiUsageBudget({ ...this.client.options(), headers,
          body: { limitUsd: limit, warnPercent: warn, enabled: this.budgetEnabled() } }));
      this.applyBudget(data as BudgetDto, etag);
      this.budgetNotice.set('Budget aggiornato.');
    } catch (error) {
      this.budgetFeedback.set(explainUsage(error));
      if (error instanceof RequestFailed && (error.status === 412 || error.code === 'budget_version_mismatch')) {
        await this.loadBudget(this.seq);
      }
    } finally {
      this.budgetSaving.set(false);
    }
  }

  protected barHeight(day: DayRow): number {
    const max = this.maxBar();
    const value = toNumber(this.metric() === 'cost' ? day.knownCostUsd : day.calls) ?? 0;
    return max > 0 ? Math.max(value > 0 ? 2 : 0, (value / max) * 100) : 0;
  }

  protected barLabel(day: DayRow): string {
    return `${day.day}: ${count(day.calls)} chiamate, costo noto ${usd(day.knownCostUsd)}${day.unknownCostCalls ? `, ${day.unknownCostCalls} senza costo` : ''}`;
  }

  protected budgetState(status: BudgetDto | null): string {
    switch (status?.state) {
      case 'ok': return 'Nei limiti';
      case 'warning': return 'Soglia di avviso raggiunta';
      case 'exceeded': return 'Budget superato';
      case 'disabled': return 'Non attivo';
      default: return 'N/D';
    }
  }

  protected budgetClass(status: BudgetDto | null): string {
    switch (status?.state) {
      case 'ok': return 'badge-success';
      case 'warning': return 'badge-warning';
      case 'exceeded': return 'badge-error';
      default: return '';
    }
  }

  /** Zero is a real "free" amount; null is unknown and must never read as zero. */
  protected positive(value: unknown): boolean { return (toNumber(value) ?? 0) > 0; }

  protected rowCost(provider: string | null, knownValue: number | string | null, unknownValue: number | string): string {
    if (provider !== null && provider !== 'OpenRouter') return 'Locale';
    const known = toNumber(knownValue);
    const unknown = toNumber(unknownValue) ?? 0;
    const base = known === null ? 'N/D' : known === 0 && unknown === 0 ? 'Gratuito ($0)' : usd(known);
    return unknown > 0 ? `${base} + ${count(unknown)} N/D` : base;
  }

  protected callCost(call: CallDto): string {
    switch (call.costStatus) {
      case 'Reported':
      case 'Reconciled': return call.costUsd === null ? 'N/D' : call.costUsd === 0 ? 'Gratuito ($0)' : usd(call.costUsd);
      case 'Pending': return 'In attesa';
      case 'NotApplicable': return 'Locale';
      default: return 'N/D';
    }
  }

  protected callModel(call: CallDto): string {
    return call.actualModel ?? call.requestedModel ?? 'N/D';
  }

  protected callOutcome(call: CallDto): string {
    if (this.callOk(call)) return 'OK';
    if (call.providerOutcome === 'Pending') return 'In corso';
    if (call.providerOutcome === 'NotDispatched') return 'Non inviata';
    if (call.errorCode === 'NoCompliantEndpoint') return 'Nessun endpoint conforme alla policy dati';
    if (call.errorCode === 'ReasoningBudgetExhausted' || call.errorCode === 'Truncated') return failureLabel(call.errorCode);
    return call.errorCode ?? [call.providerOutcome, call.validationOutcome].filter(Boolean).join(' / ');
  }

  protected callBudget(call: CallDto): string {
    const value = toNumber(call.maxOutputTokensRequested);
    return value === null ? '—' : count(value);
  }

  /** Visible (useful) output tokens; a value derived as output minus reasoning is marked, a measured one is not. */
  protected callVisible(call: CallDto): string {
    const value = toNumber(call.visibleOutputTokens);
    if (value === null) return '—';
    return count(value);
  }

  protected callOk(call: CallDto): boolean {
    return call.providerOutcome === 'Succeeded' && call.validationOutcome === 'Validated';
  }

  protected hasData(): boolean { return !!this.summary() && (toNumber(this.summary()!.calls) ?? 0) + (toNumber(this.summary()!.notDispatchedCalls) ?? 0) > 0; }
}
