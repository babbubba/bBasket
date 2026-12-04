import { Component, computed, inject, signal } from '@angular/core';
import {
  getApiV1AdminAiModels, getApiV1AdminAiProviders, getApiV1AdminAiSpecialists,
  postApiV1AdminAiModelsRefresh, putApiV1AdminAiSpecialistsBySpecialist,
} from '../api/generated/sdk.gen';
import type { CompatibilityDto, ConfigurationDto, ModelDto, ProviderDto, SelectionDto } from '../api/generated/types.gen';
import { ReceiptClient, RequestFailed } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';
import { AiAdminTabs } from './ai-admin-tabs';
import { count, dateTime, toNumber, usd } from './ai-format';

const CLOUD = 'OpenRouter';
const PAGE_SIZE = 40;

type Draft = { provider: string; model: string };
type SortKey = 'price' | 'context' | 'name';

function explainAdmin(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  switch (error.code) {
    case 'provider_unavailable': return 'Il provider scelto non è disponibile al momento.';
    case 'model_unavailable': return 'Il modello non è presente nel catalogo del provider. Aggiorna il catalogo e scegli di nuovo.';
    case 'catalog_stale': return 'Il catalogo del provider non è aggiornato. Aggiornalo e riprova.';
    case 'model_incompatible': return 'Il modello scelto non è compatibile con questo specialista.';
    case 'invalid_model_selection': return 'Selezione non valida: controlla provider e modello.';
    case 'refresh_rate_limited': return 'Catalogo aggiornato da poco: attendi circa un minuto prima di riprovare.';
    case 'model_discovery_unavailable': return 'L’elenco dei modelli non è raggiungibile. Puoi riprovare più tardi.';
  }
  switch (error.status) {
    case 401: return 'Sessione scaduta. Accedi di nuovo.';
    case 403: return 'Non hai i permessi per modificare la configurazione AI.';
    case 409: return 'Provider o modello non disponibili. Aggiorna il catalogo e riprova.';
    case 412: return 'La configurazione è stata modificata da qualcun altro. Ho ricaricato i valori correnti: ricontrolla e salva di nuovo.';
    case 422: return 'Il modello scelto non è compatibile con questo specialista.';
    case 428: return 'Ricarica la pagina prima di salvare.';
    case 429: return 'Catalogo aggiornato da poco: attendi circa un minuto prima di riprovare.';
    case 503: return 'Il servizio del provider non è disponibile. Puoi riprovare più tardi.';
    default: return 'Operazione non riuscita. Puoi riprovare.';
  }
}

function providerReason(reason: string | null): string {
  if (!reason) return '';
  if (reason === 'disabled') return 'Disattivato nella configurazione del server.';
  if (reason === 'not_configured') return 'Non configurato sul server.';
  if (reason === 'model_discovery_unavailable') return 'Elenco modelli non raggiungibile.';
  if (reason.startsWith('catalog_')) return 'Catalogo non disponibile al momento.';
  return 'Non disponibile.';
}

@Component({
  selector: 'basket-ai-admin',
  imports: [EmptyState, PageHeader, AiAdminTabs],
  providers: [ReceiptClient],
  templateUrl: './ai-admin.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-admin.css'],
})
export class AiAdmin {
  private readonly client = inject(ReceiptClient);
  private etag = '';
  protected readonly cloud = CLOUD;
  protected readonly providers = signal<ProviderDto[]>([]);
  protected readonly models = signal<ModelDto[]>([]);
  protected readonly config = signal<ConfigurationDto | null>(null);
  protected readonly selections = computed<SelectionDto[]>(() => this.config()?.selections ?? []);
  protected readonly draft = signal<Record<string, Draft>>({});
  protected readonly loading = signal(false);
  protected readonly saving = signal<string | null>(null);
  protected readonly refreshing = signal(false);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly loadErrors = signal<{ providers: string; models: string; config: string }>({ providers: '', models: '', config: '' });

  protected readonly pickerFor = signal<string | null>(null);
  protected readonly search = signal('');
  protected readonly onlyFree = signal(false);
  protected readonly onlyVision = signal(false);
  protected readonly onlyStructured = signal(false);
  protected readonly onlyCompatible = signal(true);
  protected readonly sort = signal<SortKey>('price');
  protected readonly shown = signal(PAGE_SIZE);

  protected readonly usd = usd;
  protected readonly count = count;
  protected readonly dateTime = dateTime;
  protected readonly providerReason = providerReason;
  protected discoveryDown(kind: string): boolean {
    return this.providers().some(item => item.kind === kind && item.reason === 'model_discovery_unavailable');
  }

  protected readonly localProvider = computed(() =>
    this.providers().find(provider => provider.kind !== CLOUD && provider.available)?.kind ?? '');

  protected readonly pickerModels = computed(() => {
    const specialist = this.pickerFor();
    if (!specialist) return [];
    const term = this.search().trim().toLowerCase();
    const list = this.models().filter(model => model.provider === CLOUD).filter(model => {
      if (term && !`${model.model} ${model.name ?? ''}`.toLowerCase().includes(term)) return false;
      if (this.onlyFree() && !this.isFree(model)) return false;
      if (this.onlyVision() && !this.hasVision(model)) return false;
      if (this.onlyStructured() && !model.structuredOutput) return false;
      if (this.onlyCompatible() && this.status(model, specialist) === 'Incompatible') return false;
      return true;
    });
    const key = this.sort();
    return [...list].sort((a, b) => {
      if (key === 'price') return this.priceKey(a) - this.priceKey(b) || a.model.localeCompare(b.model);
      if (key === 'context') return (toNumber(b.contextLength) ?? -1) - (toNumber(a.contextLength) ?? -1) || a.model.localeCompare(b.model);
      return (a.name ?? a.model).localeCompare(b.name ?? b.model);
    });
  });

  protected readonly cloudSelected = computed(() => this.selections().some(selection => this.providerOf(selection) === CLOUD));

  constructor() { void this.load(); }

  protected providerOf(selection: SelectionDto): string {
    return this.draft()[selection.specialist]?.provider ?? selection.provider ?? this.localProvider();
  }

  protected modelOf(selection: SelectionDto): string {
    const draft = this.draft()[selection.specialist];
    return draft ? draft.model : selection.model ?? '';
  }

  protected changed(selection: SelectionDto): boolean {
    const model = this.modelOf(selection);
    return !!model && (model !== selection.model || this.providerOf(selection) !== (selection.provider ?? this.localProvider()));
  }

  protected providerOptions(selection: SelectionDto): ProviderDto[] {
    const current = this.providerOf(selection);
    return this.providers().filter(provider => provider.available || provider.kind === current);
  }

  protected localModels(selection: SelectionDto): ModelDto[] {
    const provider = this.providerOf(selection);
    return this.models().filter(model => model.provider === provider && model.specialists.includes(selection.specialist));
  }

  protected modelInfo(selection: SelectionDto): ModelDto | undefined {
    const provider = this.providerOf(selection);
    const slug = this.modelOf(selection);
    return this.models().find(model => model.provider === provider && model.model === slug);
  }

  protected chooseProvider(selection: SelectionDto, provider: string): void {
    this.draft.update(current => ({ ...current, [selection.specialist]: { provider, model: '' } }));
    this.pickerFor.set(provider === CLOUD ? selection.specialist : null);
    this.shown.set(PAGE_SIZE);
  }

  protected chooseModel(selection: SelectionDto, model: string): void {
    this.draft.update(current => ({ ...current, [selection.specialist]: { provider: this.providerOf(selection), model } }));
  }

  protected pickCloud(selection: SelectionDto, model: ModelDto): void {
    if (this.status(model, selection.specialist) === 'Incompatible') return;
    this.chooseModel(selection, model.model);
    this.pickerFor.set(null);
  }

  protected togglePicker(specialist: string): void {
    this.pickerFor.update(current => current === specialist ? null : specialist);
    this.shown.set(PAGE_SIZE);
  }

  protected compat(model: ModelDto, specialist: string): CompatibilityDto | undefined {
    return model.compatibility.find(item => item.specialist === specialist);
  }

  protected status(model: ModelDto, specialist: string): string {
    return this.compat(model, specialist)?.status ?? (model.specialists.includes(specialist) ? 'Declared' : 'Incompatible');
  }

  protected statusLabel(model: ModelDto, specialist: string): string {
    switch (this.status(model, specialist)) {
      case 'Verified': return 'Verificato';
      case 'Declared': return 'Dichiarato, da verificare';
      default: return 'Non compatibile';
    }
  }

  protected statusClass(model: ModelDto, specialist: string): string {
    switch (this.status(model, specialist)) {
      case 'Verified': return 'badge-success';
      case 'Declared': return 'badge-warning';
      default: return 'badge-error';
    }
  }

  /**
   * Advisory (issue #2): the model has no OpenRouter endpoint compatible with the data policy in force (ZDR, protected mode). The server
   * does not flag anything in the permissive mode (ADR-35). Never blocks saving.
   */
  protected policyWarning(model: ModelDto | undefined): string | null {
    if (model?.dataPolicy?.status !== 'NoCompliantEndpoint') return null;
    switch (model.dataPolicy.reason) {
      case 'no_zdr_endpoint_free_variant':
        return 'La variante gratuita (:free) non ha endpoint a conservazione zero dei dati: le chiamate verrebbero rifiutate. Usa la variante senza «:free» oppure, accettandone i rischi, la modalità permissiva in Provider → OpenRouter.';
      case 'zdr_endpoint_parameters_unsupported':
        return 'Gli endpoint a conservazione zero dei dati di questo modello non supportano l’output JSON richiesto: le chiamate verrebbero rifiutate.';
      default:
        return 'Nessun endpoint di questo modello rispetta la policy dati (conservazione zero): le chiamate verrebbero rifiutate.';
    }
  }

  protected isFree(model: ModelDto): boolean {
    const prompt = toNumber(model.pricing?.promptPerMillion);
    const completion = toNumber(model.pricing?.completionPerMillion);
    return prompt === 0 && completion === 0;
  }

  protected hasVision(model: ModelDto): boolean {
    return model.inputModalities.some(item => item.toLowerCase() === 'image');
  }

  protected price(value: unknown): string {
    return toNumber(value) === null ? 'N/D' : `${usd(value, 4)}/1M`;
  }

  private priceKey(model: ModelDto): number {
    const prompt = toNumber(model.pricing?.promptPerMillion);
    const completion = toNumber(model.pricing?.completionPerMillion);
    return prompt === null || completion === null ? Number.POSITIVE_INFINITY : prompt + completion;
  }

  protected setFlag(target: 'onlyFree' | 'onlyVision' | 'onlyStructured' | 'onlyCompatible', value: boolean): void {
    this[target].set(value);
    this.shown.set(PAGE_SIZE);
  }

  protected setSearch(value: string): void {
    this.search.set(value);
    this.shown.set(PAGE_SIZE);
  }

  protected setSort(value: string): void {
    this.sort.set(value === 'context' || value === 'name' ? value : 'price');
  }

  protected showMore(): void { this.shown.update(value => value + PAGE_SIZE); }

  protected async load(preserveConflict = false): Promise<void> {
    if (this.loading()) return;
    if (!preserveConflict) { this.feedback.set(''); this.notice.set(''); }
    this.loading.set(true);
    const errors = { providers: '', models: '', config: '' };
    // Independent loads: one failing provider or endpoint must not blank the page.
    await Promise.all([
      this.client.read(getApiV1AdminAiProviders(this.client.options()))
        .then(result => this.providers.set(result.data), error => { errors.providers = explainAdmin(error); }),
      this.client.read(getApiV1AdminAiModels(this.client.options()))
        .then(result => this.models.set(result.data), error => { errors.models = explainAdmin(error); }),
      this.client.read(getApiV1AdminAiSpecialists(this.client.options()))
        .then(result => { this.config.set(result.data); this.etag = result.etag; this.draft.set({}); },
          error => { errors.config = explainAdmin(error); }),
    ]);
    this.loadErrors.set(errors);
    this.loading.set(false);
  }

  protected async refreshCatalog(): Promise<void> {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.feedback.set('');
    this.notice.set('');
    let message = '';
    let failure = '';
    try {
      await this.client.mutate(undefined, undefined, headers =>
        postApiV1AdminAiModelsRefresh({ ...this.client.options(30_000), headers, query: { provider: CLOUD } }));
      message = 'Catalogo OpenRouter aggiornato.';
    } catch (error) {
      failure = explainAdmin(error);
    } finally {
      this.refreshing.set(false);
    }
    const draft = this.draft();
    await this.load(true);
    this.draft.set(draft);
    this.feedback.set(failure);
    this.notice.set(message);
  }

  protected async save(selection: SelectionDto): Promise<void> {
    const model = this.modelOf(selection);
    const provider = this.providerOf(selection);
    if (this.loading() || this.saving() || !model) return;
    this.saving.set(selection.specialist);
    this.feedback.set('');
    this.notice.set('');
    try {
      const { data, etag } = await this.client.mutate(undefined, this.etag, headers =>
        putApiV1AdminAiSpecialistsBySpecialist({ ...this.client.options(), headers,
          path: { specialist: selection.specialist }, body: { provider: provider || null, model } }));
      this.config.set(data);
      this.etag = etag;
      this.draft.update(current => Object.fromEntries(Object.entries(current).filter(([key]) => key !== selection.specialist)));
      this.notice.set(`Modello di ${selection.specialist} aggiornato.`);
    } catch (error) {
      this.feedback.set(explainAdmin(error));
      if (error instanceof RequestFailed && error.status === 412) {
        this.saving.set(null);
        await this.load(true);
      }
    } finally {
      this.saving.set(null);
    }
  }
}
