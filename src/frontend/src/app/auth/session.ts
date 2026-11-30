import { Injectable, signal } from '@angular/core';
import { apiRequest } from '../api/client';
import { createWebSession, deleteSession, getCsrf, getSession } from '../api/generated/sdk.gen';
import type { SessionResponse } from '../api/generated/types.gen';

type Phase = 'unchecked' | 'authenticated' | 'anonymous' | 'unavailable' | 'signing-out' | 'logout-failed';

const unavailableMessage = 'Servizio non raggiungibile. Verifica la connessione e riprova.';

@Injectable({ providedIn: 'root' })
export class Session {
  private readonly current = signal<SessionResponse | null>(null);
  private readonly state = signal<Phase>('unchecked');
  private readonly feedback = signal('');
  private pendingRestore?: Promise<boolean>;
  private revision = 0;
  readonly principal = this.current.asReadonly();
  readonly phase = this.state.asReadonly();
  readonly message = this.feedback.asReadonly();

  expire(): void {
    if (this.state() === 'authenticated') this.reset('anonymous', 'Sessione scaduta. Accedi di nuovo.');
  }

  async restore(force = false): Promise<boolean> {
    const phase = this.state();
    if (phase === 'signing-out' || phase === 'logout-failed') return false;
    if (!force && phase !== 'unchecked') return phase === 'authenticated';

    this.pendingRestore ??= this.readSession().finally(() => this.pendingRestore = undefined);
    return this.pendingRestore;
  }

  async signIn(email: string, password: string): Promise<boolean> {
    this.reset('anonymous');
    const token = await this.csrf();
    if (!token) return this.reset('unavailable', unavailableMessage);

    const login = await createWebSession({
      ...apiRequest(),
      body: { email, password },
      headers: { 'X-CSRF-TOKEN': token },
    });
    switch (login.response?.status) {
      case 204:
        return this.readSession();
      case 401:
        return this.reset('anonymous', 'Email o password non valide.');
      case 403:
        return this.reset('anonymous', 'Il tuo account non ha accesso a bBasket.');
      case 429:
        return this.reset('anonymous', 'Troppi tentativi di accesso. Riprova più tardi.');
      default:
        return this.reset('unavailable', unavailableMessage);
    }
  }

  async signOut(): Promise<void> {
    if (this.state() === 'signing-out') return;
    this.reset('signing-out');
    const token = await this.csrf();
    if (token) {
      const logout = await deleteSession({ ...apiRequest(), headers: { 'X-CSRF-TOKEN': token } });
      if (logout.response?.status === 204 || logout.response?.status === 401) {
        this.reset('anonymous');
        return;
      }
    }
    this.reset('logout-failed', 'Non è stato possibile chiudere la sessione. Verifica la connessione e riprova.');
  }

  private async csrf(): Promise<string | undefined> {
    const { data, response } = await getCsrf(apiRequest());
    return response?.status === 200 && typeof data?.requestToken === 'string' && data.requestToken
      ? data.requestToken : undefined;
  }

  private async readSession(): Promise<boolean> {
    const revision = this.revision;
    const { data, response } = await getSession(apiRequest());
    if (revision !== this.revision) return false;
    if (response?.status === 401) return this.reset('anonymous');
    if (response?.status === 403) return this.reset('anonymous', 'Il tuo account non ha accesso a bBasket.');
    if (response?.status !== 200 || !data?.actorId
      || (data.workspaceId !== null && typeof data.workspaceId !== 'string')
      || !Array.isArray(data.capabilities)) {
      return this.reset('unavailable', unavailableMessage);
    }
    this.current.set(data);
    this.state.set('authenticated');
    this.feedback.set('');
    return true;
  }

  private reset(phase: Phase, message = ''): false {
    this.revision++;
    this.current.set(null);
    this.state.set(phase);
    this.feedback.set(message);
    return false;
  }
}
