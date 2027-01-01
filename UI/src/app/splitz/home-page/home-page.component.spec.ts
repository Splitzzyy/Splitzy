import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { renderAtWidth } from '../../testing/render-at-width';
import { categorizeExpense } from '../utils/expense-categorizer.util';
import { ExpenseCategory } from '../splitz.model';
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
    expect(page.textContent).not.toMatch(/100\+|10k\+|1k\+|thousands of users|happy users/i);
    // Not built: other apps have these in their paid plan
    expect(page.textContent).not.toMatch(/currenc|convert|itemi[sz]e|default split|percent|import/i);
    // Few, but not always the fewest: see ExpenseSimplifier
    expect(page.textContent).not.toMatch(/fewest|as few/i);
  });

  it('shows what others charge for, and that scanning is only in the Android app', () => {
    open();
    const cards = [...page.querySelectorAll('h3:not([role=img] *)')].map(h => [h.textContent!.trim(), h.nextElementSibling!.textContent!.trim()]);
    expect(cards.map(([title]) => title)).toEqual([
      'Add as many as you like', 'Find any expense in a group', 'See where the money goes', 'Scan a receipt',
      'Smart simplify', 'Smart categorisation',
      'Split it your way', 'Exact to the paisa', 'Nothing gets lost', 'Everyone is in', 'Polite reminders', 'Built-in calculator'
    ]);
    expect(cards.filter(([, text]) => /^In the Android app:/.test(text)).map(([title]) => title)).toEqual(['Scan a receipt', 'Built-in calculator']);
  });

  it('shows the categories that the expense form would pick', () => {
    open();
    for (const { text, name, category } of fixture.componentInstance.typed) {
      expect(categorizeExpense(text)).withContext(text).toBe(category);
      expect(ExpenseCategory[category]).toBe(name);
    }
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
    const levels = [...page.querySelectorAll(':is(h1, h2, h3, h4, h5, h6):not([role=img] *)')].map(h => +h.tagName[1]);
    expect(levels.filter(level => level === 1).length).toBe(1);
    expect(levels[0]).toBe(1);
    levels.forEach((level, i) => expect(level).toBeLessThanOrEqual((levels[i - 1] ?? 0) + 1));
  });

  it('shows an example that adds up', () => {
    open();
    const picture = page.querySelector('[role=img]')!;
    const amounts = (text: string) => [...text.matchAll(/₹([\d,.]+\d)/g)].map(m => +m[1].replace(/,/g, ''));
    const [dinner, scooter, hotel, ...more] = amounts(picture.textContent!);
    const [shares, [lent, fuel, back]] = [more.slice(0, 4), more.slice(4)];
    expect(more.length).toBe(7);
    expect(shares).toEqual(Array(4).fill(hotel / 4));
    expect(hotel - shares[0]).toBe(lent);
    expect(hotel - (hotel + dinner + scooter + fuel) / 4).toBe(back);
    expect(amounts(picture.ariaLabel!)).withContext('for screen readers').toEqual([hotel, back]);
  });

  it('does not scroll sideways on a phone, although the card is turned', () => {
    open();
    for (const width of [320, 360, 412, 1024]) {
      const copy = renderAtWidth(page, width);
      expect(copy.documentElement.scrollWidth).withContext(`${width}px`).toBeLessThanOrEqual(width);
      // The page cuts off what is too wide, so scrollWidth doesn't show it
      for (const card of copy.querySelectorAll('h2 ~ .grid > *, div:has(> h2) ~ .grid > *')) {
        const edge = card.getBoundingClientRect().right;
        expect(edge).withContext(`${width}px: ${card.querySelector('h3')!.textContent}`).toBeLessThanOrEqual(width - 20);
        for (const part of card.querySelectorAll('*')) expect(part.getBoundingClientRect().right).withContext(`${width}px: ${part.textContent}`).toBeLessThanOrEqual(edge - 16);
      }
      const picture = copy.querySelector('[role=img]')!;
      const { left, right } = picture.getBoundingClientRect();
      for (const part of picture.querySelectorAll('*')) {
        const box = part.getBoundingClientRect();
        if (box.width) expect(box.left >= left && box.right <= right).withContext(`${width}px: ${part.textContent}`).toBeTrue();
      }
      const amount = picture.querySelector('app-receipt header p, app-receipt p')!;
      expect(amount.scrollWidth).withContext(`${width}px: ${amount.textContent}`).toBeLessThanOrEqual(amount.clientWidth);
      copy.defaultView!.frameElement!.remove();
    }
  });

  it('says in the footer that Splitzy is a ByteGo product', () => {
    open();
    expect(page.querySelector('footer')!.textContent).toContain('Splitzy is a ByteGo product');
  });

  it('sends people who are signed in to their dashboard, and nobody else', () => {
    open();
    expect(navigate).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    open(true);
    expect(navigate).toHaveBeenCalledOnceWith('/dashboard', { replaceUrl: true });
  });
});
