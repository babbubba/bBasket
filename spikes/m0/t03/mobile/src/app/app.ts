import { Component, signal } from '@angular/core';
import { Capacitor } from '@capacitor/core';
import { Camera } from '@capacitor/camera';
import { SecureStorage } from '@aparajita/capacitor-secure-storage';
import { IonApp, IonButton, IonContent, IonHeader, IonTitle, IonToolbar } from '@ionic/angular';

const api = 'https://localhost:5443';
const accessKey = 't03.access';
type Session = { accessToken: string };

@Component({
  selector: 'app-root',
  imports: [IonApp, IonButton, IonContent, IonHeader, IonTitle, IonToolbar],
  template: `
    <ion-app>
      <ion-header><ion-toolbar><ion-title>Prova Android T03</ion-title></ion-toolbar></ion-header>
      <ion-content class="ion-padding">
        <form (submit)="$event.preventDefault(); login(email.value, password.value); password.value = ''">
          <label>Email <input #email type="email" required autocomplete="off"></label><br>
          <label>Password <input #password type="password" required autocomplete="off"></label><br>
          <ion-button type="submit">Accedi</ion-button>
        </form>
        <ion-button (click)="resume()">Riprendi sessione</ion-button>
        <ion-button (click)="logout()">Esci</ion-button>
        <ion-button (click)="capture()">Fotocamera</ion-button>
        <p><label>Scegli un file immagine <input type="file" accept="image/*" (change)="pick($event)"></label></p>
        <ion-button (click)="download()">Verifica download</ion-button>
        <p role="status">{{ status() }}</p>
      </ion-content>
    </ion-app>
  `,
})
export class App {
  readonly status = signal('Collega il dispositivo al server di prova.');
  private accessToken = '';
  private lastUpload = '';
  private uploadDigest = '';

  async login(email: string, password: string) {
    if (Capacitor.getPlatform() !== 'android') {
      this.status.set('Prova disponibile su Android.');
      return;
    }
    await this.perform(async () => {
      const result = await this.postJson('/identity/login', { email, password });
      await this.saveSession(await result.json());
      this.status.set('Sessione aperta.');
    });
  }

  async resume() {
    if (Capacitor.getPlatform() !== 'android') return;
    await this.perform(async () => {
      const token = await SecureStorage.get(accessKey);
      if (typeof token !== 'string') {
        this.status.set('Accedi per aprire una sessione.');
        return;
      }
      this.accessToken = token;
      await this.authorized('/api/me');
      this.status.set('Sessione ripresa da archivio Android.');
    });
  }

  async logout() {
    if (Capacitor.getPlatform() !== 'android') return;
    await this.perform(async () => {
      try {
        const token = this.accessToken || await SecureStorage.get(accessKey);
        if (typeof token === 'string' && token) {
          this.accessToken = token;
          await this.authorized('/api/logout', { method: 'POST' });
        }
      } finally {
        this.accessToken = '';
        this.lastUpload = '';
        this.uploadDigest = '';
        await SecureStorage.remove(accessKey);
      }
      this.status.set('Sessione chiusa.');
    });
  }

  async capture() {
    if (Capacitor.getPlatform() !== 'android') return;
    await this.perform(async () => {
      const permissions = await Camera.requestPermissions({ permissions: ['camera'] });
      if (permissions.camera !== 'granted') {
        this.status.set('Fotocamera non autorizzata. Scegli un file immagine.');
        return;
      }
      const photo = await Camera.takePhoto({ quality: 85, saveToGallery: false });
      if (!photo.webPath) throw new Error('Foto senza URI.');
      const captured = await fetch(photo.webPath);
      if (!captured.ok) throw new Error('Impossibile leggere la foto.');
      await this.upload(await captured.blob(), 'capture.jpg');
    });
  }

  async pick(event: Event) {
    const element = event.target as HTMLInputElement;
    const file = element.files?.[0];
    element.value = '';
    if (file) await this.perform(() => this.upload(file, file.name));
  }

  async download() {
    await this.perform(async () => {
      if (!this.lastUpload) throw new Error('Carica prima un’immagine.');
      const result = await this.authorized('/api/download/' + this.lastUpload);
      if (await this.digest(await result.arrayBuffer()) !== this.uploadDigest) {
        throw new Error('Il download non coincide con il file caricato.');
      }
      this.status.set('Download verificato.');
    });
  }

  private async upload(file: Blob, name: string) {
    const form = new FormData();
    form.append('image', file, name);
    const result = await this.authorized('/api/upload', { method: 'POST', body: form });
    this.lastUpload = (await result.json()).id;
    this.uploadDigest = await this.digest(await file.arrayBuffer());
    this.status.set('Immagine caricata.');
  }

  private async digest(buffer: ArrayBuffer) {
    return [...new Uint8Array(await crypto.subtle.digest('SHA-256', buffer))]
      .map(value => value.toString(16).padStart(2, '0')).join('');
  }

  private async saveSession(session: Session) {
    await SecureStorage.set(accessKey, session.accessToken);
    this.accessToken = session.accessToken;
  }

  private async authorized(path: string, options: RequestInit = {}) {
    if (!this.accessToken) throw new Error('Accedi per proseguire.');
    const headers = new Headers(options.headers);
    headers.set('Authorization', 'Bearer ' + this.accessToken);
    return this.request(path, { ...options, headers });
  }

  private async postJson(path: string, body: unknown) {
    return this.request(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
  }

  private async request(path: string, options: RequestInit) {
    const result = await fetch(api + path, { ...options, credentials: 'omit', redirect: 'error', cache: 'no-store' });
    if (result.status === 401) {
      this.accessToken = '';
      this.lastUpload = '';
      this.uploadDigest = '';
      if (Capacitor.getPlatform() === 'android') await SecureStorage.remove(accessKey);
      throw new Error('Accesso richiesto. Accedi con le credenziali di prova.');
    }
    if (!result.ok) throw new Error('Richiesta non completata (' + result.status + ').');
    return result;
  }

  private async perform(operation: () => Promise<void>) {
    try {
      await operation();
    } catch (error) {
      this.status.set(error instanceof Error ? error.message + ' Puoi riprovare o scegliere un file.' : 'Prova non completata.');
    }
  }
}
