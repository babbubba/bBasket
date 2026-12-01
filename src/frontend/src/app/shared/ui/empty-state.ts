import { Component, input } from '@angular/core';

@Component({
  selector: 'bb-empty-state',
  template: `
    <div class="card">
      <div [attr.role]="kind() === 'loading' ? 'status' : kind() === 'error' ? 'alert' : null">
        <p class="heading">{{ heading() }}</p>
        @if (description()) { <p class="description">{{ description() }}</p> }
      </div>
      <div class="actions"><ng-content select="[stateActions]" /></div>
    </div>
  `,
  styles: `
    :host { display: block; }
    .card { padding: var(--space-6); text-align: center; }
    .heading { margin: 0; font-weight: 650; }
    .description { margin: var(--space-2) 0 0; color: var(--color-text-secondary); line-height: 1.5; }
    .actions { margin-block-start: var(--space-3); }
    .actions:empty { display: none; }
  `,
})
export class EmptyState {
  readonly heading = input.required<string>();
  readonly description = input('');
  readonly kind = input<'empty' | 'loading' | 'error'>('empty');
}
