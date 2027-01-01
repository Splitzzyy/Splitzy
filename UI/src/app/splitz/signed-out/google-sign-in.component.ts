import { AfterViewInit, Component, DestroyRef, ElementRef, Injectable, NgZone, ViewChild, effect, inject, signal, untracked } from '@angular/core';
import { environment } from '../../../environments/environment';
import { ThemeService } from '../../shared/theme.service';
import { SplitzService } from '../services/splitz.service';

/** Google's script, loaded once and only when a page with the button is opened. After a failure the next page tries again. */
@Injectable({ providedIn: 'root' })
export class GoogleScript {
  url = 'https://accounts.google.com/gsi/client';
  private api?: Promise<any>;

  load(): Promise<any> {
    if (this.api) return this.api;
    const script = document.createElement('script');
    return this.api = new Promise<any>((resolve, reject) => {
      script.src = this.url;
      script.onload = () => {
        const api = (window as any).google?.accounts?.id;
        if (api) resolve(api);
        else reject(new Error('Google sign-in did not start'));
      };
      script.onerror = () => reject(new Error('Google sign-in could not be loaded'));
      document.head.append(script);
    }).catch(error => {
      script.remove();
      this.api = undefined;
      throw error;
    });
  }
}

/** Google's own button, and the line between it and the form. The form never waits for it. */
@Component({
  selector: 'app-google-sign-in',
  host: { class: 'flex flex-col gap-5' },
  template: `
    @if (state() === 'failed') {
    <p role="status" class="text-mute">Google sign-in isn't available right now. Use your email instead.</p>
    } @else {
    <div class="relative flex h-[50px] items-center justify-center">
      @if (state() === 'loading') { <div aria-hidden="true" class="absolute inset-0 rounded-full border border-edge bg-card motion-safe:animate-pulse"></div> }
      <!-- scheme-light: the button is an iframe, which browsers put on white when its color-scheme is not that of what holds it -->
      <div #button class="relative w-full scheme-light"></div>
    </div>
    <div class="flex items-center gap-3 text-sm text-mute before:flex-1 before:border-t before:border-line after:flex-1 after:border-t after:border-line">or</div>
    }`
})
export class GoogleSignInComponent implements AfterViewInit {
  @ViewChild('button') private button!: ElementRef<HTMLElement>;
  readonly state = signal<'loading' | 'ready' | 'failed'>('loading');

  private readonly script = inject(GoogleScript);
  private readonly splitzService = inject(SplitzService);
  private readonly zone = inject(NgZone);
  private readonly destroyRef = inject(DestroyRef);
  private readonly theme = inject(ThemeService);

  constructor() {
    // Drawn again in the other colors when the theme changes
    effect(() => {
      this.theme.dark();
      if (untracked(this.state) === 'ready') this.script.load().then(google => {
        if (!this.destroyRef.destroyed) this.draw(google);
      });
    });
  }

  ngAfterViewInit(): void {
    this.script.load().then(google => {
      if (this.destroyRef.destroyed) return;
      google.initialize({
        client_id: environment.googleClientId,
        // Google calls it outside the Angular zone
        callback: (response: any) => this.zone.run(() => this.splitzService.handleGoogleSignIn(response)),
        auto_prompt: false
      });
      this.draw(google);
      this.state.set('ready');
      this.redrawOnResize(google);
    }).catch(error => {
      console.error(error);
      this.state.set('failed');
    });
  }

  /** Google's button keeps the width it was drawn with. Drawn again once the window stops changing: each time loads an iframe. */
  private redrawOnResize(google: any): void {
    this.zone.runOutsideAngular(() => {
      let timer: ReturnType<typeof setTimeout>;
      const observer = new ResizeObserver(() => {
        clearTimeout(timer);
        timer = setTimeout(() => this.width && this.width !== this.drawnWidth && this.draw(google), 200);
      });
      observer.observe(this.button.nativeElement);
      this.destroyRef.onDestroy(() => {
        observer.disconnect();
        clearTimeout(timer);
      });
    });
  }

  private drawnWidth = 0;

  private get width(): number {
    return Math.min(this.button.nativeElement.clientWidth, 400); // the most Google allows
  }

  private draw(google: any): void {
    const button = this.button.nativeElement;
    button.replaceChildren();
    google.renderButton(button, {
      theme: this.theme.dark() ? 'filled_black' : 'outline',
      size: 'large',
      shape: 'pill',
      text: 'continue_with',
      width: this.drawnWidth = this.width
    });
  }
}
