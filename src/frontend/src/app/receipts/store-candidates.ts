import { Component, input, output } from '@angular/core';
import { IonButton } from '@ionic/angular';
import type { ReceiptStoreCandidate } from '../api/generated/types.gen';
import { describeStore, evidenceChips, storeMatches } from '../shared/store-text';

/** Candidati del riconoscimento con le prove (CAP, città, civico, codice, P. IVA): suggerimenti, mai un'assegnazione automatica. */
@Component({
  selector: 'bb-store-candidates',
  imports: [IonButton],
  templateUrl: './store-candidates.html',
  styleUrls: ['./receipts.css', './store.css'],
})
export class StoreCandidates {
  readonly candidates = input.required<readonly ReceiptStoreCandidate[]>();
  readonly disabled = input(false);
  readonly actionLabel = input('Usa questo');
  readonly picked = output<string>();
  protected readonly describe = describeStore;
  protected readonly chips = evidenceChips;
  protected readonly matches = storeMatches;

  protected similarity(value: ReceiptStoreCandidate['similarity']): string {
    const number = Number(value);
    return value == null || !Number.isFinite(number) ? '' : `Somiglianza del testo ${Math.round(number * 100)}%`;
  }
}
