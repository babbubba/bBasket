import { provideIonicAngular } from '@ionic/angular';
import { bootstrapApplication } from '@angular/platform-browser';
import { App } from './app/app';

bootstrapApplication(App, { providers: [provideIonicAngular()] })
    .catch(error => console.error(error));
