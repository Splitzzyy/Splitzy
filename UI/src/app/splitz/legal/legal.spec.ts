import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { NavigationEnd, provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { filter, firstValueFrom } from 'rxjs';
import { routes } from '../../app.routes';

// /terms and /privacy (#273)
describe('Legal pages', () => {
  let page: HTMLElement;

  async function open(path: string) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter(routes)] });
    TestBed.inject(Router).setUpLocationChangeListener(); // for going back, as in the app
    const harness = await RouterTestingHarness.create(path);
    harness.detectChanges();
    page = harness.routeNativeElement!;
  }
  beforeEach(() => localStorage.removeItem('userId'));

  for (const [path, heading, updated] of [['/terms', 'Terms', '2 January 2027'], ['/privacy', 'Privacy', '2 January 2027']]) {
    it(`${path} opens without signing in`, async () => {
      await open(path);
      expect(TestBed.inject(Location).path()).toBe(path);
      expect([...page.querySelectorAll('h1')].map(h => h.textContent)).toEqual([heading]);
      expect(page.textContent).withContext('a date of its own').toContain(`Last updated: ${updated}`);
      expect(page.querySelector<HTMLAnchorElement>('a[href^="mailto:"]')!.href).toBe('mailto:support@bytego.app');
      expect(page.querySelector('a[href="#"], a[href=""]')).toBeNull();
    });
  }

  it('says that the Android app itself comes from GitHub, not only its updates', async () => {
    await open('/privacy');
    expect(page.textContent).toContain('the Android app and its updates are downloaded from there');
  });

  it('names the company that delivers the emails', async () => {
    await open('/privacy');
    expect(page.textContent).toContain('Resend delivers our emails');
    expect(page.textContent).not.toContain('Google delivers our emails');
  });

  it('promises no emails about outages: nothing sends them any more (#312)', async () => {
    await open('/privacy');
    expect(page.textContent).toContain('We send emails to confirm your address');
    expect(page.textContent).not.toContain('Splitzy is down');
  });

  describe('Back', () => {
    const location = () => TestBed.inject(Location);
    const press = async () => {
      const arrived = firstValueFrom(TestBed.inject(Router).events.pipe(filter(event => event instanceof NavigationEnd)));
      [...document.querySelectorAll('button')].find(b => b.textContent!.trim() === 'Back')!.click();
      await arrived;
      return location().path();
    };

    it('goes to where the person came from in the app', async () => {
      await open('/register');
      await TestBed.inject(Router).navigateByUrl('/privacy');
      expect(location().getState()).toEqual(jasmine.objectContaining({ navigationId: 2 }));
      expect(await press()).toBe('/register');
    });

    it('goes to the start when the page was opened from elsewhere, also after a detour', async () => {
      await open('/terms');
      await TestBed.inject(Router).navigateByUrl('/privacy');
      expect(await press()).toBe('/terms');
      expect(await press()).toBe('/welcome');
    });
  });
});
