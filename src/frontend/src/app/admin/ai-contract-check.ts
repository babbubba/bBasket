import { Component, computed, inject, input, signal } from '@angular/core';
import { postApiV1AdminAiModelsProbe, postApiV1AdminAiModelsVerifyContract } from '../api/generated/sdk.gen';
import type { AiProbeResult, AiVerificationResult, ReasoningRequest } from '../api/generated/types.gen';
import { ApiClient, RequestFailed } from '../shared/api-client';
import { explainProblem } from '../shared/problems';
import { count, millis, toNumber, usd } from './ai-format';
import { checkLabel, failureLabel, reasoningCodeLabel, saveCodeMessage, verifyWarningLabel } from './ai-reasoning';

/** What the checks send: the form values of the specialist, saved or not. `invalid` is the local validation message ('' when fine). */
export interface CheckCandidate {
  readonly specialist: string;
  readonly provider: string;
  readonly model: string;
  readonly reasoning: ReasoningRequest | null;
  readonly maxOutputTokens: number | null;
  readonly invalid: string;
}

type Busy = '' | 'probe' | 'verify';

/**
 * The two distinct actions on a selected model. "Controllo raggiungibilità" is the existing minimal probe: it does not
 * certify the contract. "Verifica contratto" is a billed call on a synthetic receipt, with the reasoning and budget of the form.
 */
@Component({
  selector: 'basket-ai-contract-check',
  providers: [ApiClient],
  templateUrl: './ai-contract-check.html',
  styleUrls: ['../catalog/catalog-ui.css', './ai-contract-check.css'],
})
export class AiContractCheck {
  private readonly client = inject(ApiClient);

  readonly candidate = input.required<CheckCandidate>();
  readonly disabled = input(false);

  protected readonly busy = signal<Busy>('');
  protected readonly confirming = signal(false);
  protected readonly feedback = signal('');
  protected readonly probe = signal<{ model: string; result: AiProbeResult } | null>(null);
  protected readonly verification = signal<{ model: string; result: AiVerificationResult } | null>(null);

  protected readonly count = count;
  protected readonly millis = millis;
  protected readonly usd = usd;
  protected readonly checkLabel = checkLabel;
  protected readonly failureLabel = failureLabel;
  protected readonly warningLabel = verifyWarningLabel;
  protected readonly reasoningLabel = reasoningCodeLabel;

  protected readonly verifiable = computed(() => this.candidate().specialist === 'ReceiptExtractor' && this.candidate().provider === 'OpenRouter');
  protected readonly verifyHint = computed(() => {
    if (this.candidate().specialist !== 'ReceiptExtractor') return 'La verifica del contratto è disponibile solo per ReceiptExtractor.';
    if (this.candidate().provider !== 'OpenRouter') return 'La verifica del contratto è disponibile solo per i modelli OpenRouter.';
    return '';
  });

  protected cost(value: unknown): string {
    const amount = toNumber(value);
    return amount === null ? 'N/D' : amount === 0 ? 'Gratuito ($0)' : usd(amount);
  }

  protected percent(value: unknown): string {
    const amount = toNumber(value);
    return amount === null ? 'N/D' : `${Math.round(amount)}%`;
  }

  /** Reasoning/visible tokens: a derived value (output minus reasoning) is marked, never shown as measured. */
  protected visible(result: AiVerificationResult): string {
    if (toNumber(result.visibleOutputTokens) === null) return 'N/D';
    return `${count(result.visibleOutputTokens)} ${result.visibleOutputMeasured ? '(misurati)' : '(derivati: output − reasoning)'}`;
  }

  protected ask(): void {
    if (this.busy() || this.disabled() || this.candidate().invalid || !this.verifiable()) return;
    this.confirming.set(true);
  }

  protected async runProbe(): Promise<void> {
    const target = this.candidate();
    if (this.busy() || this.disabled() || !target.model) return;
    this.busy.set('probe');
    this.feedback.set('');
    this.confirming.set(false);
    try {
      const { data } = await this.client.mutate(undefined, undefined, headers =>
        postApiV1AdminAiModelsProbe({ ...this.client.options(60_000), headers,
          body: { specialist: target.specialist, provider: target.provider, model: target.model } }));
      this.probe.set({ model: target.model, result: data });
    } catch (error) {
      this.feedback.set(this.explain(error));
    } finally {
      this.busy.set('');
    }
  }

  protected async runVerify(): Promise<void> {
    const target = this.candidate();
    if (this.busy() || this.disabled() || !target.model || target.invalid || !this.verifiable()) return;
    this.busy.set('verify');
    this.feedback.set('');
    this.confirming.set(false);
    try {
      const { data } = await this.client.mutate(undefined, undefined, headers =>
        postApiV1AdminAiModelsVerifyContract({ ...this.client.options(180_000), headers,
          body: { specialist: target.specialist, provider: target.provider, model: target.model,
            reasoning: target.reasoning, maxOutputTokens: target.maxOutputTokens } }));
      this.verification.set({ model: target.model, result: data });
    } catch (error) {
      this.feedback.set(this.explain(error));
    } finally {
      this.busy.set('');
    }
  }

  private explain(error: unknown): string {
    if (error instanceof RequestFailed) {
      const specific = saveCodeMessage(error);
      if (specific) return specific;
      if (error.status === 429) return 'Prova eseguita da poco o già in corso: attendi circa un minuto prima di riprovare.';
      if (error.status === 409) return 'Budget mensile OpenRouter esaurito: la chiamata non è stata inviata.';
    }
    return explainProblem(error);
  }
}
