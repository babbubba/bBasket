import { Component, input } from '@angular/core';

@Component({
  selector: 'bb-page-header',
  template: `
    <header>
      <div>
        <h1>{{ heading() }}</h1>
        @if (description()) { <p>{{ description() }}</p> }
      </div>
      <div class="actions"><ng-content select="[pageActions]" /></div>
    </header>
  `,
  styles: `
    :host { display: block; margin-block-end: var(--space-6); }
    header {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      flex-wrap: wrap;
      gap: var(--space-4);
    }
    h1 { margin: 0; }
    p { margin: var(--space-2) 0 0; color: var(--color-text-secondary); line-height: 1.5; }
    .actions:empty { display: none; }
  `,
})
export class PageHeader {
  readonly heading = input.required<string>();
  readonly description = input('');
}
