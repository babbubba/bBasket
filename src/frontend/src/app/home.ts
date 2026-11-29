import { Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Session } from './auth/session';

@Component({
  template: `
    <section class="panel home">
      <h1>Area personale</h1>
      <button class="button button-secondary" type="button" (click)="leave()">Esci</button>
    </section>
  `,
})
export class Home {
  private readonly session = inject(Session);
  private readonly router = inject(Router);

  protected async leave(): Promise<void> {
    if (this.session.phase() === 'signing-out') return;
    const completion = this.session.signOut();
    await this.router.navigateByUrl('/accedi', { replaceUrl: true });
    await completion;
  }
}
