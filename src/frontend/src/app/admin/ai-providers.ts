import { Component } from '@angular/core';
import { PageHeader } from '../shared/ui/page-header';
import { AiAdminTabs } from './ai-admin-tabs';
import { AiProviderCard } from './ai-provider-card';

@Component({
  selector: 'basket-ai-providers',
  imports: [PageHeader, AiAdminTabs, AiProviderCard],
  template: `
    <bb-page-header heading="Amministrazione AI"
      description="Provider: URL, abilitazione e chiave. Le modifiche sono attive subito, senza riavvio." />
    <basket-ai-admin-tabs />
    <basket-ai-provider-card provider="OpenRouter" title="OpenRouter" />
    <basket-ai-provider-card provider="Sparky" title="llama.cpp (Sparky)" />
  `,
  styles: `basket-ai-provider-card + basket-ai-provider-card { margin-block-start: var(--space-4); }`,
})
export class AiProviders {}
