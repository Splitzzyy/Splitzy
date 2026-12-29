import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { renderAtWidth } from '../../testing/render-at-width';
import { HomePageComponent } from './home-page.component';

describe('HomePageComponent', () => {
  let fixture: ComponentFixture<HomePageComponent>;
  let page: HTMLElement;
  let navigate: jasmine.Spy;

  function open(signedIn = false) {
    localStorage.clear();
    if (signedIn) localStorage.setItem('userId', '7');
    TestBed.configureTestingModule({
      imports: [HomePageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    navigate = spyOn(TestBed.inject(Router), 'navigateByUrl');
    fixture = TestBed.createComponent(HomePageComponent);
    fixture.detectChanges();
    page = fixture.nativeElement;
  }

  afterEach(() => localStorage.clear());

  const links = (label: string) => [...page.querySelectorAll('a')].filter(a => a.textContent!.trim() === label).map(a => a.getAttribute('href'));

  it('claims nothing that is not true', () => {
    open();
    expect(page.textContent).not.toMatch(/100\+|10k\+|1k\+|thousands of users|happy users|scan/i);
    // Few, but not always the fewest: see ExpenseSimplifier
    expect(page.textContent).not.toMatch(/fewest|as few/i);
  });

  it('leads to log in and sign up with real links', () => {
    open();
    expect(links('Log in')).toEqual(['/login']);
    expect(links('Sign up')).toEqual(['/register']);
    expect(links('Create a free account')).toEqual(['/register', '/register']);
    expect(links('Source code')).toEqual(['https://github.com/Splitzzyy/Splitzy']);
    expect(links('Report a problem')).toEqual(['https://github.com/Splitzzyy/Splitzy/issues']);
    expect([links('Terms'), links('Privacy')]).toEqual([['/terms'], ['/privacy']]);
    expect(page.querySelectorAll('button').length).toBe(0);
  });

  it('offers our Android app, not the other Splitzy on Google Play', () => {
    open();
    expect(links('Download for Android')).toEqual(['https://github.com/Splitzzyy/Splitzy/releases/latest']);
    expect(page.textContent).toContain('scroll down to Assets and choose app-release.apk');
    expect(page.innerHTML).not.toContain('play.google.com');
  });

  it('has one h1, and headings in order', () => {
    open();
    const levels = [...page.querySelectorAll('h1, h2, h3, h4, h5, h6')].map(h => +h.tagName[1]);
    expect(levels.filter(level => level === 1).length).toBe(1);
    expect(levels[0]).toBe(1);
    levels.forEach((level, i) => expect(level).toBeLessThanOrEqual((levels[i - 1] ?? 0) + 1));
  });

  it('shows an example that adds up', () => {
    open();
    const amounts = [...page.querySelector('[role=img]')!.textContent!.matchAll(/₹([\d,.]+\d)/g)].map(m => +m[1].replace(/,/g, ''));
    const [spent, hotel, dinner, scooter, fuel, back] = amounts;
    expect(amounts.length).toBe(6);
    expect(hotel + dinner + scooter + fuel).toBe(spent);
    expect(hotel - spent / 4).toBe(back);
  });

  it('does not scroll sideways on a phone, although the card is turned', () => {
    open();
    for (const width of [320, 360, 412, 1024]) {
      const copy = renderAtWidth(page, width);
      expect(copy.documentElement.scrollWidth).withContext(`${width}px`).toBeLessThanOrEqual(width);
      copy.defaultView!.frameElement!.remove();
    }
  });

  it('sends people who are signed in to their dashboard, and nobody else', () => {
    open();
    expect(navigate).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    open(true);
    expect(navigate).toHaveBeenCalledOnceWith('/dashboard', { replaceUrl: true });
  });
});
