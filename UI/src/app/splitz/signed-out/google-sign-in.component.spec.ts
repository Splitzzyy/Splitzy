import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { NgZone } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { environment } from '../../../environments/environment';
import { until } from '../../testing/http-testing';
import { ThemeService } from '../../shared/theme.service';
import { SplitzService } from '../services/splitz.service';
import { GoogleScript, GoogleSignInComponent } from './google-sign-in.component';

// What the page uses of https://accounts.google.com/gsi/client
const FAKE = `data:text/javascript,${encodeURIComponent(`
  window.gsi = { scripts: (window.gsi?.scripts ?? 0) + 1, calls: [] };
  window.google = { accounts: { id: {
    initialize: options => gsi.calls.push(options),
    renderButton: (element, options) => { gsi.options = options; element.textContent = 'Continue with Google'; }
  } } };`)}`;

describe('GoogleSignInComponent', () => {
  const gsi = () => (window as any).gsi;
  let script: GoogleScript;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    script = TestBed.inject(GoogleScript);
    script.url = FAKE;
  });
  afterEach(() => {
    localStorage.clear();
    delete (window as any).google;
    delete (window as any).gsi;
    document.querySelectorAll('script[src^="data:"], script[src*="missing-script"]').forEach(s => s.remove());
  });

  const open = () => {
    const fixture = TestBed.createComponent(GoogleSignInComponent);
    fixture.detectChanges();
    return fixture;
  };

  it('is the script of Google, which only this page loads', () => {
    expect(new GoogleScript().url).toBe('https://accounts.google.com/gsi/client');
  });

  it("shows Google's button, and signs in with its answer", async () => {
    const page = open();
    await until(() => page.componentInstance.state() === 'ready');
    expect(page.nativeElement.textContent).toContain('Continue with Google');
    expect(gsi().calls[0].client_id).toBe(environment.googleClientId);
    expect(gsi().options.width).toBeLessThanOrEqual(400);

    const navigate = spyOn(TestBed.inject(Router), 'navigateByUrl').and.callFake(async () => NgZone.isInAngularZone());
    const credential = `x.${btoa(JSON.stringify({ email: 'ann@example.com', name: 'Ann' }))}.x`;
    gsi().calls[0].callback({ credential });
    const sent = TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.GOOGLELOGIN}`);
    expect(sent.request.body).toEqual({ idToken: credential });
    sent.flush({ success: true, data: { id: 7, token: 'x' } });
    expect(localStorage.getItem('userId')).toBe('7');
    expect(localStorage.getItem('userEmail')).toBe('ann@example.com');
    expect(navigate).toHaveBeenCalledOnceWith('/dashboard', { replaceUrl: true });
  });

  it('has the colors of the chosen theme, also when it changes', async () => {
    const theme = TestBed.inject(ThemeService);
    theme.choose('dark');
    const page = open();
    await until(() => page.componentInstance.state() === 'ready');
    expect(gsi().options.theme).toBe('filled_black');
    theme.choose('light');
    page.detectChanges();
    await until(() => gsi().options.theme === 'outline');
    expect(page.nativeElement.textContent.match(/Continue with Google/g).length).toBe(1);
    expect(gsi().calls.length).withContext('initialized once').toBe(1);
  });

  it('draws nothing when the page is left right after the theme changed', async () => {
    const theme = TestBed.inject(ThemeService);
    theme.choose('dark');
    const page = open();
    await until(() => page.componentInstance.state() === 'ready');
    theme.choose('light');
    page.detectChanges();
    page.destroy();
    await new Promise(resolve => setTimeout(resolve));
    expect(gsi().options.theme).toBe('filled_black');
  });

  it('is drawn again in the new width when the window changes, once', async () => {
    const page = open();
    const host: HTMLElement = page.nativeElement;
    host.style.width = '380px';
    document.body.append(host);
    await until(() => page.componentInstance.state() === 'ready');
    await until(() => gsi().options.width === 380);
    const draw = spyOn((window as any).google.accounts.id, 'renderButton').and.callThrough();
    for (const width of [360, 340, 272]) {
      host.style.width = width + 'px';
      await new Promise(resolve => setTimeout(resolve, 30));
    }
    await until(() => gsi().options.width === 272);
    expect(draw).toHaveBeenCalledTimes(1);
    host.style.width = '300px';
    page.destroy();
    await new Promise(resolve => setTimeout(resolve, 260));
    expect(draw).withContext('after leaving').toHaveBeenCalledTimes(1);
    host.remove();
  });

  it('says so when Google sends no answer', async () => {
    const page = open();
    await until(() => page.componentInstance.state() === 'ready');
    const show = spyOn(TestBed.inject(SplitzService), 'show');
    gsi().calls[0].callback({});
    expect(show).toHaveBeenCalledOnceWith('Google sign-in failed. Please try again.', 'error');
  });

  it('loads the script once, and shows the button on every page', async () => {
    for (let i = 1; i <= 3; i++) {
      const page = open();
      await until(() => page.componentInstance.state() === 'ready');
      expect(gsi().calls.length).toBe(i);
      expect(page.nativeElement.textContent).toContain('Continue with Google');
      page.destroy();
    }
    expect(gsi().scripts).toBe(1);
  });

  it('does nothing when the script arrives after the page was left', async () => {
    open().destroy();
    await until(() => !!gsi());
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(gsi().calls.length).toBe(0);
  });

  it('points to the email form when the script is blocked, and tries again on the next page', async () => {
    spyOn(console, 'error');
    script.url = '/missing-script.js';
    const page = open();
    await until(() => page.componentInstance.state() === 'failed');
    page.detectChanges();
    expect(page.nativeElement.textContent).toContain('Use your email instead');
    page.destroy();
    expect(document.querySelector('script[src*="missing-script"]')).toBeNull();

    script.url = FAKE;
    const next = open();
    await until(() => next.componentInstance.state() === 'ready');
  });
});
