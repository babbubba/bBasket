import { Component, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { PageHeader } from '../shared/ui/page-header';
import { Session } from './session';

@Component({
  imports: [PageHeader],
  templateUrl: './login.html',
  styleUrl: './login.css',
})
export class Login {
  protected readonly session = inject(Session);
  protected readonly pending = signal(false);
  private readonly router = inject(Router);

  protected async submit(event: SubmitEvent, email: string, password: HTMLInputElement): Promise<void> {
    event.preventDefault();
    if (this.pending()) return;

    this.pending.set(true);
    const input = password.value;
    password.value = '';
    try {
      if (await this.session.signIn(email, input)) {
        await this.router.navigateByUrl('/', { replaceUrl: true });
      }
    } finally {
      this.pending.set(false);
    }
  }

  protected async retry(): Promise<void> {
    if (this.pending()) return;
    this.pending.set(true);
    try {
      if (await this.session.restore(true)) {
        await this.router.navigateByUrl('/', { replaceUrl: true });
      }
    } finally {
      this.pending.set(false);
    }
  }
}
