import { AfterViewInit, Component, DestroyRef, ElementRef, Injectable, NgZone, ViewChild, inject, signal } from '@angular/core';
import { environment } from '../../../environments/environment';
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
      <div #button class="relative w-full"></div>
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

  ngAfterViewInit(): void {
    this.script.load().then(google => {
      if (this.destroyRef.destroyed) return;
      const button = this.button.nativeElement;
      google.initialize({
        client_id: environment.googleClientId,
        // Google calls it outside the Angular zone
        callback: (response: any) => this.zone.run(() => this.splitzService.handleGoogleSignIn(response)),
        auto_prompt: false
      });
      google.renderButton(button, {
        theme: matchMedia('(prefers-color-scheme: dark)').matches ? 'filled_black' : 'outline',
        size: 'large',
        shape: 'pill',
        text: 'continue_with',
        width: Math.min(button.clientWidth, 400) // the most Google allows
      });
      this.state.set('ready');
    }).catch(error => {
      console.error(error);
      this.state.set('failed');
    });
  }
}
