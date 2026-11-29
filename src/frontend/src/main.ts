import { registerLocaleData } from '@angular/common';
import localeIt from '@angular/common/locales/it';
import { isDevMode, LOCALE_ID } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { provideServiceWorker } from '@angular/service-worker';
import { provideIonicAngular } from '@ionic/angular';
import { App } from './app/app';
import { routes } from './app/routes';

registerLocaleData(localeIt);

bootstrapApplication(App, {
  providers: [
    { provide: LOCALE_ID, useValue: 'it-IT' },
    provideIonicAngular({ rippleEffect: false }),
    provideRouter(routes),
    provideServiceWorker('ngsw-worker.js', { enabled: !isDevMode() }),
  ],
}).catch(() => console.error('Avvio di bBasket non riuscito.'));
