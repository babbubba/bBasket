import { DOCUMENT } from '@angular/common';
import { Injectable, inject, signal } from '@angular/core';

type Preference = 'system' | 'light' | 'dark';
const preferenceKey = 'bbasket.theme';

function isPreference(value: string | null): value is Preference {
  return value === 'system' || value === 'light' || value === 'dark';
}

@Injectable({ providedIn: 'root' })
export class Theme {
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly colors = this.window?.matchMedia('(prefers-color-scheme: dark)');
  private readonly selected = signal(this.readPreference());
  readonly preference = this.selected.asReadonly();

  constructor() {
    this.colors?.addEventListener('change', () => this.apply());
    this.apply();
  }

  set(value: string): void {
    if (!isPreference(value)) return;
    this.selected.set(value);
    try {
      this.window?.localStorage.setItem(preferenceKey, value);
    } catch {
      // Keep the selection in memory when browser storage is unavailable.
    }
    this.apply();
  }

  private readPreference(): Preference {
    try {
      const value = this.window?.localStorage.getItem(preferenceKey) ?? null;
      return isPreference(value) ? value : 'system';
    } catch {
      return 'system';
    }
  }

  private apply(): void {
    const dark = this.selected() === 'dark'
      || (this.selected() === 'system' && this.colors?.matches === true);
    const document = this.window?.document;
    document?.documentElement.classList.toggle('ion-palette-dark', dark);
    const lightTheme = document?.querySelector<HTMLMetaElement>('meta[name="theme-color"]');
    if (lightTheme) lightTheme.content = dark ? '#171e19' : '#f4f4ee';
  }
}
