import { Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  deleteApiV1AdminAiProvidersByProviderSettings, getApiV1AdminAiProvidersByProviderSettings,
  postApiV1AdminAiProvidersByProviderSettingsTest, putApiV1AdminAiProvidersByProviderSettings,
} from '../api/generated/sdk.gen';
import type { ApiKeyActionDto, ConnectionTestDto, DataModeDto, ProviderSettingsDto, SaveProviderSettings } from '../api/generated/types.gen';
import { ReceiptClient, RequestFailed } from '../receipts/receipt-client';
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

function explainProvider(error: unknown, hosts: { cloud: boolean; allowed: string[] } = { cloud: true, allowed: [] }): { message: string; field: 'url' | 'apiKey' | 'dataMode' | '' } {
  if (!(error instanceof RequestFailed)) return { message: 'Operazione non riuscita. Puoi riprovare.', field: '' };
  const url = (message: string) => ({ message, field: 'url' as const });
  switch (error.code) {
    case 'invalid_url': return url('URL non valido.');
    case 'url_too_long': return url('URL troppo lungo.');
    case 'url_scheme_not_allowed': return url('Schema non consentito: OpenRouter richiede https.');
    case 'url_credentials_not_allowed': return url('L’URL non deve contenere utente o password.');
    case 'url_query_not_allowed': return url('L’URL non deve contenere parametri o frammenti.');
    case 'url_path_invalid': return url('Percorso non valido (llama.cpp usa il percorso /v1).');
    case 'url_host_not_allowed': return url(hosts.allowed.length ? `Host non consentito. Usa uno degli host elencati: ${hosts.allowed.join(', ')}.`
      : hosts.cloud ? 'Solo l’host predefinito (openrouter.ai) o gli host autorizzati dal deploy.' : 'Host non consentito dalla configurazione del deploy (es. loopback).');
    case 'invalid_api_key': return { message: 'Chiave non valida: niente spazi o caratteri di controllo.', field: 'apiKey' };
    case 'api_key_required': return { message: 'L’URL punta a un host diverso: la chiave corrente non viene trasferita. Inserisci una nuova chiave oppure scegli “Rimuovi”.', field: 'apiKey' };
    case 'data_mode_ack_required': return { message: 'Per passare alla modalità permissiva conferma di aver letto le conseguenze.', field: 'dataMode' };
    case 'data_mode_not_supported': return { message: 'La policy sui dati è prevista solo per OpenRouter.', field: '' };
    case 'provider_not_applicable': return { message: 'Questo provider non è applicabile nella modalità del deploy.', field: '' };
    case 'if_match_required': case 'invalid_if_match': return { message: 'Errore interno del client: ricarica la pagina.', field: '' };
  }
  switch (error.status) {
    case 401: return { message: 'Sessione scaduta. Accedi di nuovo.', field: '' };
    case 403: return { message: 'Non hai i permessi per modificare la configurazione AI.', field: '' };
    case 412: return { message: 'Le impostazioni sono state modificate da qualcun altro. Ho ricaricato i valori correnti: ricontrolla e salva di nuovo.', field: '' };
    case 429: return { message: 'Troppe prove di connessione: attendi circa un minuto.', field: '' };
    case 503: return { message: 'Servizio non disponibile. Puoi riprovare più tardi.', field: '' };
    default: return { message: 'Operazione non riuscita. Puoi riprovare.', field: '' };
  }
}

function hostOf(value: string | null | undefined): string {
  try { return value ? new URL(value).origin : ''; } catch { return ''; }
}

@Component({
  selector: 'basket-ai-provider-card',
  imports: [RouterLink],
  providers: [ReceiptClient],
  templateUrl: './ai-provider-card.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-provider-card.css'],
})
export class AiProviderCard {
  private readonly client = inject(ReceiptClient);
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
