import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { environment } from '../../../environments/environment';
import { GoogleScript } from '../signed-out/google-sign-in.component';
import { savePendingInvite } from '../utils/pending-invite.util';
import { LoginPageComponent } from './login-page.component';
import { renderAtWidth } from '../../testing/render-at-width';

const LOGIN = `${environment.apiBaseUrl}${environment.endpoints.LOGIN}`;
const INVITE = 'abcdefghijklmnopqrs_-1';

describe('LoginPageComponent', () => {
  let fixture: ComponentFixture<LoginPageComponent>;
  let page: HTMLElement;
  let http: HttpTestingController;
  let navigate: jasmine.Spy;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      imports: [LoginPageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    spyOn(TestBed.inject(GoogleScript), 'load').and.returnValue(new Promise(() => { })); // it never arrives
    http = TestBed.inject(HttpTestingController);
    navigate = spyOn(TestBed.inject(Router), 'navigateByUrl');
    fixture = TestBed.createComponent(LoginPageComponent);
    page = fixture.nativeElement;
    fixture.detectChanges();
  });
  afterEach(() => localStorage.clear());

  const input = (id: string) => page.querySelector<HTMLInputElement>(`#${id}`)!;
  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  function logIn(password = 'secret') {
    for (const [id, value] of [['email', 'ann@example.com'], ['password', password]]) {
      input(id).value = value;
      input(id).dispatchEvent(new Event('input'));
    }
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    refresh();
  }
  const alert = () => page.querySelector('[role=alert]')?.textContent?.replace(/\s+/g, ' ').trim();
  const refuse = (status: number, body: object | null) => {
    http.expectOne(LOGIN).flush(body, { status, statusText: 'Error' });
    refresh();
  };

  it('signs in and opens the dashboard, or the invite opened before', () => {
    for (const [invite, target] of [[null, '/dashboard'], [INVITE, `/join/${INVITE}`]]) {
      if (invite) savePendingInvite(invite);
      logIn();
      const sent = http.expectOne(LOGIN);
      expect(sent.request.body).toEqual({ email: 'ann@example.com', password: 'secret' });
      sent.flush({ success: true, message: 'Login successful', data: { id: 7, token: 'x' } });
      refresh();
      expect(localStorage.getItem('userId')).toBe('7');
      expect(localStorage.getItem('userEmail')).toBe('ann@example.com');
      expect(localStorage.getItem('token')).toBe('x');
      expect(navigate.calls.mostRecent().args).toEqual([target, { replaceUrl: true }]);
    }
  });

  it('accepts every password the API may know, also a short old one', () => {
    logIn('abc');
    expect(http.expectOne(LOGIN).request.body.password).toBe('abc');
  });

  it('sends once at a time, and nothing without an email and a password', () => {
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    refresh();
    http.expectNone(LOGIN);
    expect(input('email').getAttribute('aria-invalid')).toBe('true');
    expect(input('password').getAttribute('aria-invalid')).toBe('true');
    logIn();
    logIn();
    http.expectOne(LOGIN);
  });

  it('says that email and password do not match, and keeps the email', () => {
    logIn();
    refuse(401, { success: false, message: 'Invalid credentials' });
    expect(alert()).toBe("That email and password don't match. Check both, or reset your password.");
    expect(input('email').value).toBe('ann@example.com');
    logIn();
    http.expectOne(LOGIN);
  });

  it('says that Google can create an account, with the terms and the privacy page in a new tab', () => {
    expect(page.textContent).toContain('Continuing with Google creates an account if you have none.');
    expect([...page.querySelectorAll('a[target=_blank]')].map(a => a.getAttribute('href'))).toEqual(['/terms', '/privacy']);
  });

  it('offers a new link when the email is not verified yet', () => {
    logIn();
    refuse(401, { success: false, message: 'Please verify your email before logging in' });
    expect(alert()).toContain('Please verify your email before logging in');
    const again = page.querySelector<HTMLAnchorElement>('[role=alert] a')!;
    expect(again.getAttribute('href')).toBe('/verify-email');
    again.click();
    expect(navigate.calls.mostRecent().args[1].state).toEqual({ email: 'ann@example.com' });
  });

  for (const [status, body, message] of [
    [401, { success: false, message: 'Another reason' }, 'Another reason'],
    [429, null, 'Too many tries. Wait a minute, then try again.'],
    [500, null, 'Something went wrong. Please try again.']
  ] as const) {
    it(`shows "${message}"`, () => {
      logIn();
      refuse(status, body);
      expect(alert()).toBe(message);
      expect(page.querySelector('[role=alert] a')).toBeNull();
    });
  }

  it('works with a password manager, and has no "Remember me"', () => {
    expect(input('email').autocomplete as string).toBe('email');
    expect(input('password').autocomplete as string).toBe('current-password');
    expect(page.querySelectorAll('form button[type=submit]').length).toBe(1);
    expect(page.querySelector('input[type=checkbox]')).toBeNull();
    expect(page.textContent).not.toMatch(/remember/i);
  });

  it('leads to sign up and to a new password without loading the app again', () => {
    for (const path of ['/register', '/forgot-password']) {
      page.querySelector<HTMLAnchorElement>(`a[href="${path}"]`)!.click();
      expect(navigate.calls.mostRecent().args[0].toString()).toBe(path);
    }
  });

  it('has the form on the left of the example from 1024px, and only the form below; screen readers get no example', () => {
    expect(page.querySelector('app-receipt')!.getAttribute('aria-hidden')).toBe('true');
    for (const width of [320, 1023, 1024, 1920]) {
      const copy = renderAtWidth(page, width);
      const [form, example] = ['main', 'aside'].map(name => copy.querySelector(name)!.getBoundingClientRect());
      expect(example.width > 0).withContext(`${width}px`).toBe(width >= 1024);
      if (example.width) expect(form.right).withContext(`${width}px`).toBeLessThanOrEqual(example.left);
      expect(copy.documentElement.scrollWidth).withContext(`${width}px`).toBeLessThanOrEqual(width);
      copy.defaultView!.frameElement!.remove();
    }
  });

  it('shows another example on every page and every few seconds, not while the pointer is on it, and none for later once closed', () => {
    const title = () => page.querySelector('app-receipt h3')!.textContent;
    fixture.destroy();
    jasmine.clock().install();
    try {
      const open = () => { fixture = TestBed.createComponent(LoginPageComponent); page = fixture.nativeElement; fixture.detectChanges(); };
      const wait = () => { jasmine.clock().tick(6000); fixture.detectChanges(); return title(); };
      open();
      const first = title();
      const aside = page.querySelector('aside')!;
      aside.dispatchEvent(new Event('mouseenter'));
      expect(wait()).toBe(first);
      aside.dispatchEvent(new Event('mouseleave'));
      const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
      const second = wait();
      expect(second === first).toBe(still);
      fixture.destroy();
      open();
      expect([first, second]).not.toContain(title());
    } finally {
      jasmine.clock().uninstall();
    }
  });
});
