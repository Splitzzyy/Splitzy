import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { environment } from '../../../environments/environment';
import { GoogleScript } from '../signed-out/google-sign-in.component';
import { RegisterPageComponent } from './register-page.component';

const SIGNUP = `${environment.apiBaseUrl}${environment.endpoints.REGISTER}`;

describe('RegisterPageComponent', () => {
  let fixture: ComponentFixture<RegisterPageComponent>;
  let page: HTMLElement;
  let http: HttpTestingController;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      imports: [RegisterPageComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    spyOn(TestBed.inject(GoogleScript), 'load').and.returnValue(new Promise(() => { })); // it never arrives
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(RegisterPageComponent);
    page = fixture.nativeElement;
    fixture.detectChanges();
  });

  const input = (id: string) => page.querySelector<HTMLInputElement>(`#${id}`)!;
  const refresh = () => {
    fixture.componentRef.changeDetectorRef.markForCheck();
    fixture.detectChanges();
  };
  function fill(values: Record<string, string> = {}) {
    for (const [id, value] of Object.entries({ name: 'Ann', email: 'ann@example.com', password: 'long enough', ...values })) {
      input(id).value = value;
      input(id).dispatchEvent(new Event('input'));
      input(id).dispatchEvent(new Event('blur'));
    }
    refresh();
  }
  const submit = () => {
    page.querySelector('form')!.dispatchEvent(new Event('submit'));
    refresh();
  };
  /** What is written next to the field, when it is marked as wrong. */
  const problem = (id: string) => input(id).getAttribute('aria-invalid') === 'true'
    ? page.querySelector(`#${input(id).getAttribute('aria-describedby')}`)!.textContent!.trim() : null;

  for (const name of ["O'Brien", 'José', 'अनन्या', 'X', 'n'.repeat(100), '  Ann  ']) {
    it(`accepts the name ${name.slice(0, 20)} (${name.length})`, () => {
      fill({ name });
      submit();
      expect(http.expectOne(SIGNUP).request.body).toEqual({ name: name.trim(), email: 'ann@example.com', password: 'long enough' });
    });
  }

  for (const [name, message] of [['', 'Enter your name.'], ['   ', 'Enter your name.'], ['n'.repeat(101), 'Use at most 100 characters.']]) {
    it(`refuses a name of ${name.length} ${name.trim() ? 'characters' : 'spaces'}`, () => {
      fill({ name });
      submit();
      http.expectNone(SIGNUP);
      expect(problem('name')).toBe(message);
    });
  }

  for (const [password, accepted] of [['1234567', false], ['12345678', true], ['a'.repeat(128), true], ['a'.repeat(129), false], ['onlylowercase', true]] as const) {
    it(`${accepted ? 'accepts' : 'refuses'} a password of ${password.length} characters`, () => {
      fill({ password });
      submit();
      expect(http.match(SIGNUP).length).toBe(accepted ? 1 : 0);
      expect(problem('password')).toBe(accepted ? null : password.length < 8 ? '1 more to go. Use at least 8 characters.' : 'Use at most 128 characters.');
    });
  }

  it('asks for the password once, and shows it on demand', () => {
    expect(page.querySelectorAll('input').length).toBe(3);
    expect(input('password').type).toBe('password');
    page.querySelector<HTMLButtonElement>('button[aria-label="Show password"]')!.click();
    refresh();
    expect(input('password').type).toBe('text');
    expect(page.querySelector('button[aria-label="Hide password"]')).not.toBeNull();
  });

  it('works with a password manager', () => {
    expect(['name', 'email', 'password'].map(id => input(id).autocomplete as string)).toEqual(['name', 'email', 'new-password']);
    expect(page.querySelectorAll('form button[type=submit]').length).toBe(1);
  });

  it('leads to the terms and the privacy page, in a new tab that keeps the form', () => {
    expect(page.querySelector('a[href="#"]')).toBeNull();
    expect([...page.querySelectorAll<HTMLAnchorElement>('a[target=_blank]')].map(a => [a.getAttribute('href'), a.textContent]))
      .toEqual([['/terms', 'terms'], ['/privacy', 'privacy page']]);
  });

  it('goes on to "Check your email", with the address outside the URL', () => {
    const navigate = spyOn(TestBed.inject(Router), 'navigate');
    fill();
    submit();
    submit(); // once only
    http.expectOne(SIGNUP).flush({ success: true, message: 'Signup successful', data: { id: 7 } }, { status: 201, statusText: 'Created' });
    expect(navigate).toHaveBeenCalledOnceWith(['/verify-email'], { state: { email: 'ann@example.com' } });
  });

  it('shows what the API refuses next to the field, until it is changed', () => {
    fill();
    submit();
    http.expectOne(SIGNUP).flush({ success: false, message: 'Email already exists' }, { status: 400, statusText: 'Bad Request' });
    refresh();
    expect(problem('email')).toBe('Email already exists');
    expect(input('name').value).toBe('Ann');

    fill({ email: 'other@example.com' });
    expect(problem('email')).toBeNull();
    submit();
    http.expectOne(SIGNUP).flush({ title: 'One or more validation errors occurred.', errors: { Name: ['Too long'], Password: ['Too short'] } },
      { status: 400, statusText: 'Bad Request' });
    refresh();
    expect(problem('name')).toBe('Too long');
    expect(problem('password')).toBe('Too short');
    expect(page.querySelector('[role=alert]')).toBeNull();
  });

  for (const [status, message] of [[500, 'Signup failed. Please try again.'], [429, 'Too many tries. Wait a minute, then try again.'], [0, 'Could not reach Splitzy. Check your connection and try again.']] as const) {
    it(`says why above the form after ${status || 'a lost connection'}, and can be sent again`, () => {
      fill();
      submit();
      const sent = http.expectOne(SIGNUP);
      if (status) sent.flush(status === 500 ? { success: false, message } : null, { status, statusText: 'Error' });
      else sent.error(new ProgressEvent('error'));
      refresh();
      expect(page.querySelector('[role=alert]')!.textContent!.trim()).toBe(message);
      submit();
      http.expectOne(SIGNUP);
    });
  }
});
