import { Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  deleteApiV1AdminAiProvidersByProviderSettings, getApiV1AdminAiProvidersByProviderSettings,
  postApiV1AdminAiProvidersByProviderSettingsTest, putApiV1AdminAiProvidersByProviderSettings,
} from '../api/generated/sdk.gen';
import type { ApiKeyActionDto, ConnectionTestDto, DataModeDto, ProviderSettingsDto, SaveProviderSettings } from '../api/generated/types.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explainProblem, type ProblemContext } from '../shared/problems';
import { dateTime, toNumber } from './ai-format';

const SOURCE: Record<string, string> = { database: 'database (impostato da amministratore)', deployment: 'configurazione del deploy', default: 'valore predefinito' };
const STATE: Record<string, string> = { configured: 'Configurato', notConfigured: 'Non configurato', disabled: 'Disabilitato' };
const STATE_HELP: Record<string, string> = {
  configured: 'URL e credenziali presenti: il provider è utilizzabile.',
  notConfigured: 'Abilitato ma mancano URL o chiave: nessuna richiesta viene inviata.',
  disabled: 'Disabilitato: gli specialisti non possono usarlo.',
};
const TEST: Record<string, string> = {
  ok: 'Connessione riuscita.', unauthorized: 'Credenziali rifiutate (401/403).', rate_limited: 'Il servizio ha limitato le richieste (429).',
  redirect_refused: 'Il servizio risponde con un reindirizzamento, non consentito.', http_error: 'Il servizio ha risposto con un errore.',
  unreachable: 'Servizio non raggiungibile.', timeout: 'Tempo scaduto.', not_configured: 'Nulla da provare: provider disabilitato o non configurato.',
};

type DataMode = DataModeDto;
type ProviderField = 'url' | 'apiKey' | 'dataMode' | '';

/** Only the routing of an error to its form field is local; the messages come from the shared catalogue (shared/problems.ts). */
const FIELD_BY_CODE: Readonly<Record<string, ProviderField>> = {
  invalid_url: 'url', url_too_long: 'url', url_scheme_not_allowed: 'url', url_credentials_not_allowed: 'url',
  url_query_not_allowed: 'url', url_path_invalid: 'url', url_host_not_allowed: 'url',
  invalid_api_key: 'apiKey', api_key_required: 'apiKey', data_mode_ack_required: 'dataMode',
};

/** What only this card knows: the hosts the deploy allows, the reload it does on 412, and that its only 429 is the connection test. */
function providerContext(hosts: { cloud: boolean; allowed: string[] }): ProblemContext {
  return {
    codes: {
      url_host_not_allowed: hosts.allowed.length ? `Host non consentito. Usa uno degli host elencati: ${hosts.allowed.join(', ')}.`
        : hosts.cloud ? 'Solo l’host predefinito (openrouter.ai) o gli host autorizzati dal deploy.' : 'Host non consentito dalla configurazione del deploy (es. loopback).',
    },
    statuses: {
      412: 'Le impostazioni sono state modificate da qualcun altro. Ho ricaricato i valori correnti: ricontrolla e salva di nuovo.',
      429: 'Troppe prove di connessione: attendi circa un minuto.',
    },
  };
}

function explainProvider(error: unknown, hosts: { cloud: boolean; allowed: string[] } = { cloud: true, allowed: [] }): { message: string; field: ProviderField } {
  const field = error instanceof RequestFailed ? FIELD_BY_CODE[error.code] ?? '' : '';
  return { message: explainProblem(error, providerContext(hosts)), field };
}

function hostOf(value: string | null | undefined): string {
  try { return value ? new URL(value).origin : ''; } catch { return ''; }
}

@Component({
  selector: 'basket-ai-provider-card',
  imports: [RouterLink],
  providers: [ApiClient],
  templateUrl: './ai-provider-card.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-provider-card.css'],
})
export class AiProviderCard {
  private readonly client = inject(ApiClient);
  private etag = '';

  readonly provider = input.required<string>();
  readonly title = input.required<string>();
  protected readonly isCloud = computed(() => this.provider() === 'OpenRouter');

  protected readonly settings = signal<ProviderSettingsDto | null>(null);
  protected readonly loading = signal(false);
  protected readonly busy = signal<'' | 'save' | 'reset' | 'test'>('');
  protected readonly loadError = signal('');
  protected readonly feedback = signal('');
  protected readonly notice = signal('');
  protected readonly fieldError = signal<{ url: string; apiKey: string; dataMode: string }>({ url: '', apiKey: '', dataMode: '' });
  protected readonly testResult = signal<{ result: ConnectionTestDto; saved: boolean } | null>(null);
  protected readonly confirmReset = signal(false);

  protected readonly url = signal('');
  protected readonly enabled = signal(false);
  protected readonly action = signal<ApiKeyActionDto>('keep');
  // Write-only: lives only in the field until the request is sent, then it is cleared.
  protected readonly apiKey = signal('');
  // Data-retention policy (OpenRouter only, ADR-35): protected is the default; relaxing needs an explicit acknowledgement.
  protected readonly dataMode = signal<DataMode>('protected');
  protected readonly dataAck = signal(false);

  protected readonly stateLabel = (state: string) => STATE[state] ?? state;
  protected readonly stateHelp = (state: string) => STATE_HELP[state] ?? '';
  protected readonly sourceLabel = (source: string) => SOURCE[source] ?? source;
  protected readonly testLabel = (status: string) => TEST[status] ?? 'Esito non riconosciuto.';
  protected readonly dateTime = dateTime;
  protected readonly toNumber = toNumber;

  protected readonly hostChanged = computed(() => {
    const current = this.settings();
    const before = hostOf(current?.url);
    const after = hostOf(this.url().trim());
    const hasKey = !!current?.hasApiKey || current?.apiKeySource === 'deployment';
    return hasKey && !!before && !!after && before !== after && this.action() !== 'replace' && this.action() !== 'remove';
  });

  /** The mode in force on the server (protected when the provider has no data policy). */
  protected readonly savedMode = computed<DataMode>(() => this.settings()?.dataPolicy?.mode === 'permissive' ? 'permissive' : 'protected');
  /** Moving from the protected to the permissive mode: the one change that needs the acknowledgement. */
  protected readonly relaxing = computed(() => this.isCloud() && this.dataMode() === 'permissive' && this.savedMode() !== 'permissive');

  protected readonly dirty = computed(() => {
    const current = this.settings();
    if (!current) return false;
    return this.url().trim() !== (current.url ?? current.defaultUrl ?? '') || this.enabled() !== current.enabled
      || this.action() !== 'keep' || (this.isCloud() && this.dataMode() !== this.savedMode());
  });

  constructor() { queueMicrotask(() => void this.load()); }

  protected async load(): Promise<void> {
    if (this.loading()) return;
    this.loading.set(true);
    this.loadError.set('');
    try {
      const { data, etag } = await this.client.read(getApiV1AdminAiProvidersByProviderSettings({
        ...this.client.options(), path: { provider: this.provider() } }));
      this.apply(data, etag);
    } catch (error) {
      this.loadError.set(explainProvider(error).message);
    } finally {
      this.loading.set(false);
    }
  }

  private apply(data: ProviderSettingsDto, etag: string): void {
    this.settings.set(data);
    this.etag = etag;
    this.url.set(data.url ?? data.defaultUrl ?? '');
    this.enabled.set(data.enabled);
    this.action.set('keep');
    this.apiKey.set('');
    this.dataMode.set(data.dataPolicy?.mode === 'permissive' ? 'permissive' : 'protected');
    this.dataAck.set(false);
    this.fieldError.set({ url: '', apiKey: '', dataMode: '' });
    this.confirmReset.set(false);
  }

  protected setDataMode(value: string): void {
    this.dataMode.set(value === 'permissive' ? 'permissive' : 'protected');
    this.dataAck.set(false);
    this.fieldError.update(errors => ({ ...errors, dataMode: '' }));
  }

  protected setAction(value: string): void {
    this.action.set(value as ApiKeyActionDto);
    if (value !== 'replace') this.apiKey.set('');
  }

  protected useDefaultUrl(): void {
    const value = this.settings()?.defaultUrl;
    if (value) this.url.set(value);
  }

  protected async save(): Promise<void> {
    if (this.busy() || this.loading()) return;
    const action = this.action();
    const key = this.apiKey();
    if (action === 'replace' && !key.trim()) {
      this.fieldError.set({ url: '', apiKey: 'Inserisci la nuova chiave oppure scegli un’altra operazione.', dataMode: '' });
      return;
    }
    if (this.relaxing() && !this.dataAck()) {
      this.fieldError.set({ url: '', apiKey: '', dataMode: 'Conferma di aver letto le conseguenze per passare alla modalità permissiva.' });
      return;
    }
    const body: SaveProviderSettings = { url: this.url().trim(), enabled: this.enabled(), apiKeyAction: action,
      apiKey: action === 'replace' ? key : null };
    // Only the explicit choice of the admin is sent; the acknowledgement travels only with the move to the permissive mode.
    if (this.isCloud()) {
      body.dataMode = this.dataMode();
      body.acknowledgeDataMode = this.relaxing() ? true : null;
    }
    this.apiKey.set('');
    this.busy.set('save');
    this.resetMessages();
    try {
      const { data, etag } = await this.client.mutate(undefined, this.etag, headers =>
        putApiV1AdminAiProvidersByProviderSettings({ ...this.client.options(), headers,
          path: { provider: this.provider() }, body }));
      this.apply(data, etag);
      this.testResult.set(null);
      this.notice.set('Impostazioni salvate e già attive. I job in coda o in corso per questo provider falliscono con “provider_settings_changed”: rielaborali. Controlla gli specialisti per il catalogo modelli aggiornato.');
    } catch (error) {
      await this.fail(error);
    } finally {
      this.busy.set('');
    }
  }

  protected async reset(): Promise<void> {
    if (this.busy() || this.loading()) return;
    this.busy.set('reset');
    this.resetMessages();
    try {
      const { data, etag } = await this.client.mutate(undefined, this.etag, headers =>
        deleteApiV1AdminAiProvidersByProviderSettings({ ...this.client.options(), headers,
          path: { provider: this.provider() } }));
      this.apply(data, etag);
      this.testResult.set(null);
      this.notice.set('Ripristinata la configurazione del deploy. I job in coda o in corso per questo provider vanno rielaborati.');
    } catch (error) {
      await this.fail(error);
    } finally {
      this.busy.set('');
      this.confirmReset.set(false);
    }
  }

  protected async test(): Promise<void> {
    if (this.busy() || this.loading()) return;
    const candidate = this.dirty() || (this.action() === 'replace' && !!this.apiKey());
    const body = candidate
      ? { url: this.url().trim() || null, apiKey: this.action() === 'replace' && this.apiKey() ? this.apiKey() : null }
      : { url: null, apiKey: null };
    this.busy.set('test');
    this.resetMessages();
    try {
      const { data } = await this.client.mutate(undefined, undefined, headers =>
        postApiV1AdminAiProvidersByProviderSettingsTest({ ...this.client.options(30_000), headers,
          path: { provider: this.provider() }, body }));
      this.testResult.set({ result: data, saved: !candidate });
      if (!candidate) {
        const { data: fresh, etag } = await this.client.read(getApiV1AdminAiProvidersByProviderSettings({
          ...this.client.options(), path: { provider: this.provider() } }));
        this.settings.set(fresh);
        this.etag = etag;
      }
    } catch (error) {
      this.feedback.set(explainProvider(error).message);
    } finally {
      this.busy.set('');
    }
  }

  private resetMessages(): void {
    this.feedback.set('');
    this.notice.set('');
    this.fieldError.set({ url: '', apiKey: '', dataMode: '' });
  }

  private async fail(error: unknown): Promise<void> {
    const { message, field } = explainProvider(error, { cloud: this.isCloud(), allowed: this.settings()?.allowedHosts ?? [] });
    if (field) this.fieldError.set({ url: field === 'url' ? message : '', apiKey: field === 'apiKey' ? message : '', dataMode: field === 'dataMode' ? message : '' });
    else this.feedback.set(message);
    if (error instanceof RequestFailed && error.status === 412) {
      this.feedback.set(message);
      await this.load();
    }
  }
}
