import { Injectable, computed, effect, signal } from '@angular/core';

export type ThemeChoice = 'device' | 'light' | 'dark';

/** localStorage, for this browser: 'light' or 'dark'. Anything else means the device's theme. */
const KEY = 'theme';

/** Light or dark: the person's choice, or what the device has now. index.html does the same before the app starts. */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly device = matchMedia('(prefers-color-scheme: dark)');
  private readonly deviceDark = signal(this.device.matches);
  private readonly saved = signal(this.read());
  readonly choice = this.saved.asReadonly();
  readonly dark = computed(() => this.choice() === 'device' ? this.deviceDark() : this.choice() === 'dark');

  constructor() {
    this.device.addEventListener('change', event => this.deviceDark.set(event.matches));
    // Chosen in another tab
    window.addEventListener('storage', () => this.saved.set(this.read()));
    effect(() => {
      const theme = this.dark() ? 'dark' : 'light';
      const root = document.documentElement;
      root.setAttribute('data-theme', theme);
      root.style.colorScheme = theme;
      document.querySelector('meta[name="theme-color"]')?.setAttribute('content', this.dark() ? '#0B1415' : '#007A55');
    });
  }

  choose(choice: ThemeChoice): void {
    if (choice === 'device') localStorage.removeItem(KEY);
    else localStorage.setItem(KEY, choice);
    this.saved.set(choice);
  }

  private read(): ThemeChoice {
    const saved = localStorage.getItem(KEY);
    return saved === 'light' || saved === 'dark' ? saved : 'device';
  }
}
