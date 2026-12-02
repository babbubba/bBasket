import { inject } from '@angular/core';
import { CanActivateFn, Router, Routes } from '@angular/router';
import { Session } from './auth/session';

function requireCapability(capability?: string): CanActivateFn {
  return async () => {
    const session = inject(Session);
    const router = inject(Router);
    if (!await session.restore()) return router.createUrlTree(['/accedi']);
    return !capability || session.principal()?.capabilities.includes(capability) ? true : router.createUrlTree(['/']);
  };
}

const requireWorkspace: CanActivateFn = async () => {
  const session = inject(Session);
  const router = inject(Router);
  if (!await session.restore()) return router.createUrlTree(['/accedi']);
  return !!session.principal()?.workspaceId || router.createUrlTree(['/']);
};

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'Area personale · bBasket',
    canActivate: [async () => {
      const session = inject(Session);
      const router = inject(Router);
      return await session.restore() ? true : router.createUrlTree(['/accedi']);
    }],
    loadComponent: () => import('./home').then(module => module.Home),
  },
  {
    path: 'accedi',
    title: 'Accedi · bBasket',
    canActivate: [async () => {
      const session = inject(Session);
      const router = inject(Router);
      return await session.restore() ? router.createUrlTree(['/']) : true;
    }],
    loadComponent: () => import('./auth/login').then(module => module.Login),
  },
  {
    path: 'catalogo',
    title: 'Catalogo · bBasket',
    canActivate: [requireCapability()],
    loadComponent: () => import('./catalog/catalog').then(module => module.Catalog),
  },
  {
    path: 'admin/ai',
    title: 'Amministrazione AI · bBasket',
    canActivate: [requireCapability('AiConfigurationAdmin')],
    loadComponent: () => import('./admin/ai-admin').then(module => module.AiAdmin),
  },
  {
    path: 'admin/ai/provider',
    title: 'Provider AI · bBasket',
    canActivate: [requireCapability('AiConfigurationAdmin')],
    loadComponent: () => import('./admin/ai-providers').then(module => module.AiProviders),
  },
  {
    path: 'admin/ai/consumi',
    title: 'Consumi AI · bBasket',
    canActivate: [requireCapability('AiConfigurationAdmin')],
    loadComponent: () => import('./admin/ai-usage').then(module => module.AiUsage),
  },
  {
    path: 'proposte',
    title: 'Le mie proposte · bBasket',
    canActivate: [requireCapability()],
    loadComponent: () => import('./proposals/proposals').then(module => module.Proposals),
  },
  {
    path: 'nutrizione',
    title: 'Nutrizione · bBasket',
    canActivate: [requireCapability()],
    loadComponent: () => import('./nutrition/nutrition').then(module => module.Nutrition),
  },
  {
    path: 'spesa',
    title: 'La mia spesa · bBasket',
    canActivate: [requireWorkspace],
    loadComponent: () => import('./prices/spending').then(module => module.Spending),
  },
  {
    path: 'prezzi',
    title: 'Prezzi · bBasket',
    canActivate: [requireWorkspace],
    loadComponent: () => import('./prices/prices').then(module => module.Prices),
  },
  {
    path: 'prezzi/fonti',
    title: 'Perché i miei prezzi non sono condivisi? · bBasket',
    canActivate: [requireWorkspace],
    loadComponent: () => import('./prices/price-sources').then(module => module.PriceSources),
  },
  // Percorsi precedenti: restano validi e aprono l'ambito corrispondente della pagina Prezzi.
  { path: 'acquisti', pathMatch: 'full', redirectTo: () => inject(Router).parseUrl('/prezzi?ambito=personali') },
  { path: 'mercato', pathMatch: 'full', redirectTo: () => inject(Router).parseUrl('/prezzi?ambito=mercato') },
  {
    path: 'impostazioni',
    title: 'Impostazioni · bBasket',
    canActivate: [requireCapability()],
    loadComponent: () => import('./settings/settings').then(module => module.Settings),
  },
  {
    path: 'revisione-catalogo',
    title: 'Revisione catalogo · bBasket',
    canActivate: [requireCapability('CatalogCurator')],
    loadComponent: () => import('./curation/curation').then(module => module.Curation),
  },
  { path: '**', redirectTo: '' },
];
