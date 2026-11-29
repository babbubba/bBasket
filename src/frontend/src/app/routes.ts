import { inject } from '@angular/core';
import { Router, Routes } from '@angular/router';
import { Session } from './auth/session';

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
  { path: '**', redirectTo: '' },
];
