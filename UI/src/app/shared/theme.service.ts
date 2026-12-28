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
    window.addEventListener('storage', ({ key }) => {
      if (key === null || key === KEY) this.saved.set(this.read()); // null: everything was cleared
    });
    effect(() => {
      const theme = this.dark() ? 'dark' : 'light';
      const root = document.documentElement;
      root.setAttribute('data-theme', theme);
      root.style.colorScheme = theme;
      document.querySelector('meta[name="theme-color"]')?.setAttribute('content', this.dark() ? '#0B1415' : '#007A55');
    });
  }

  choose(choice: ThemeChoice): void {
    try {
      if (choice === 'device') localStorage.removeItem(KEY);
      else localStorage.setItem(KEY, choice);
    } catch { } // blocked by the browser: the choice holds for this visit
    this.saved.set(choice);
  }

  private read(): ThemeChoice {
    try {
      const saved = localStorage.getItem(KEY);
      if (saved === 'light' || saved === 'dark') return saved;
    } catch { } // blocked by the browser: the app must still start
    return 'device';
  }
}
