import { Location } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { routes } from '../../app.routes';

// /terms and /privacy (#273)
describe('Legal pages', () => {
  let page: HTMLElement;

  async function open(path: string) {
    TestBed.configureTestingModule({ providers: [provideRouter(routes)] });
    const harness = await RouterTestingHarness.create(path);
    harness.detectChanges();
    page = harness.routeNativeElement!;
  }
  beforeEach(() => localStorage.removeItem('userId'));

  for (const [path, heading] of [['/terms', 'Terms'], ['/privacy', 'Privacy']]) {
    it(`${path} opens without signing in`, async () => {
      await open(path);
      expect(TestBed.inject(Location).path()).toBe(path);
      expect([...page.querySelectorAll('h1')].map(h => h.textContent)).toEqual([heading]);
      expect(page.textContent).toMatch(/Last updated: \d{1,2} \w+ \d{4}/);
      expect(page.querySelector<HTMLAnchorElement>('a[href^="mailto:"]')!.href).toBe('mailto:info.splitzy@gmail.com');
      expect(page.querySelector('a[href="#"], a[href=""]')).toBeNull();
    });
  }

  it('Back goes to where the person came from, and to the start in a new tab', async () => {
    await open('/privacy');
    const length = spyOnProperty(History.prototype, 'length').and.returnValue(2);
    const back = spyOn(history, 'back');
    const navigate = spyOn(TestBed.inject(Router), 'navigateByUrl');
    const press = () => [...page.querySelectorAll('button')].find(b => b.textContent!.trim() === 'Back')!.click();
    press();
    expect([back.calls.count(), navigate.calls.count()]).toEqual([1, 0]);
    length.and.returnValue(1);
    press();
    expect(back).toHaveBeenCalledTimes(1);
    expect(navigate).toHaveBeenCalledOnceWith('/');
  });
});
