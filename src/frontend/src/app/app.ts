import { Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { IonApp, IonContent } from '@ionic/angular';
import { Theme } from './theme';

@Component({
  selector: 'app-root',
  imports: [IonApp, IonContent, RouterOutlet],
  templateUrl: './app.html',
})
export class App {
  protected readonly theme = inject(Theme);
}
