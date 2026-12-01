import { Component, input } from '@angular/core';

@Component({
  selector: 'bb-status-badge',
  template: `<span [class]="'badge badge-' + tone()">{{ label() }}</span>`,
})
export class StatusBadge {
  readonly label = input.required<string>();
  readonly tone = input<'neutral' | 'success' | 'warning' | 'error' | 'info'>('neutral');
}
