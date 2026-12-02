import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';

@Component({
  selector: 'basket-ai-admin-tabs',
  imports: [RouterLink, RouterLinkActive],
  template: `
    <nav class="ai-tabs" aria-label="Sezioni amministrazione AI">
      <a class="btn btn-secondary" routerLink="/admin/ai/provider" routerLinkActive="active" ariaCurrentWhenActive="page">Provider</a>
      <a class="btn btn-secondary" routerLink="/admin/ai" routerLinkActive="active" ariaCurrentWhenActive="page"
        [routerLinkActiveOptions]="{ exact: true }">Specialisti</a>
      <a class="btn btn-secondary" routerLink="/admin/ai/consumi" routerLinkActive="active" ariaCurrentWhenActive="page">Consumi</a>
    </nav>
  `,
  styles: `
    :host { display: block; margin-block-end: var(--space-4); }
    .ai-tabs { display: flex; flex-wrap: wrap; gap: var(--space-2); }
    .ai-tabs a { text-decoration: none; }
    .ai-tabs a.active { background: var(--color-selected-bg); color: var(--color-selected-text); }
  `,
})
export class AiAdminTabs {}
