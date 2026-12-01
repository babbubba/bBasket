import { Component, computed, inject, signal } from '@angular/core';
import { getApiV1AdminAiModels, getApiV1AdminAiSpecialists, putApiV1AdminAiSpecialistsBySpecialist } from '../api/generated/sdk.gen';
import type { ConfigurationDto, ModelDto, SelectionDto } from '../api/generated/types.gen';
import { ReceiptClient, RequestFailed } from '../receipts/receipt-client';
import { EmptyState } from '../shared/ui/empty-state';
import { PageHeader } from '../shared/ui/page-header';

function explainAdmin(error: unknown): string {
  if (!(error instanceof RequestFailed)) return 'Operazione non riuscita. Puoi riprovare.';
  switch (error.status) {
    case 401: return 'Sessione scaduta. Accedi di nuovo.';
    case 403: return 'Non hai i permessi per modificare la configurazione AI.';
    case 412: return 'La configurazione è stata modificata da qualcun altro. Ho ricaricato i valori correnti: ricontrolla e salva di nuovo.';
    case 422: return 'Il modello scelto non è compatibile con questo specialista.';
    default: return 'Operazione non riuscita. Puoi riprovare.';
  }
}

@Component({
  selector: 'basket-ai-admin',
  imports: [EmptyState, PageHeader],
  providers: [ReceiptClient],
  templateUrl: './ai-admin.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-admin.css'],
})
export class AiAdmin {
  private readonly client = inject(ReceiptClient);
  private etag = '';
  protected readonly models = signal<ModelDto[]>([]);
  protected readonly config = signal<ConfigurationDto | null>(null);
  protected readonly selections = computed<SelectionDto[]>(() => this.config()?.selections ?? []);
  protected readonly draft = signal<Record<string, string>>({});
  protected readonly busy = signal(false);
  protected readonly saving = signal<string | null>(null);
  protected readonly feedback = signal('');
  protected readonly notice = signal('');

  constructor() { void this.load(); }

  protected compatible(specialist: string): ModelDto[] {
    return this.models().filter(model => model.specialists.includes(specialist));
  }

  protected chosen(selection: SelectionDto): string {
    return this.draft()[selection.specialist] ?? selection.model ?? '';
  }

  protected pick(specialist: string, value: string): void {
    this.draft.update(current => ({ ...current, [specialist]: value }));
  }

  protected async load(preserveConflict = false): Promise<void> {
    if (this.busy()) return;
    if (!preserveConflict) this.feedback.set('');
    this.busy.set(true);
    try {
      const [models, config] = await Promise.all([
        this.client.read(getApiV1AdminAiModels(this.client.options())),
        this.client.read(getApiV1AdminAiSpecialists(this.client.options())),
      ]);
      this.models.set(models.data);
      this.config.set(config.data);
      this.etag = config.etag;
      this.draft.set({});
    } catch (error) {
      this.feedback.set(explainAdmin(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async save(selection: SelectionDto): Promise<void> {
    const model = this.chosen(selection);
    if (this.busy() || !model) return;
    this.saving.set(selection.specialist);
    this.busy.set(true);
    this.feedback.set('');
    this.notice.set('');
    try {
      const { data, etag } = await this.client.mutate(undefined, this.etag, headers =>
        putApiV1AdminAiSpecialistsBySpecialist({ ...this.client.options(), headers,
          path: { specialist: selection.specialist }, body: { model } }));
      this.config.set(data);
      this.etag = etag;
      this.draft.update(current => Object.fromEntries(Object.entries(current).filter(([key]) => key !== selection.specialist)));
      this.notice.set(`Modello di ${selection.specialist} aggiornato.`);
    } catch (error) {
      this.feedback.set(explainAdmin(error));
      if (error instanceof RequestFailed && error.status === 412) {
        this.busy.set(false);
        this.saving.set(null);
        await this.load(true);
      }
    } finally {
      this.saving.set(null);
      this.busy.set(false);
    }
  }
}
