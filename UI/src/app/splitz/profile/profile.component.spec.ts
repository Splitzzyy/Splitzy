import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../../../environments/environment';
import { routes } from '../../app.routes';
import { authInterceptor } from '../../interceptors/auth.interceptor';
import { sentRequests } from '../../testing/http-testing';
import { renderAtWidth } from '../../testing/render-at-width';
import { ApiAvailabilityService } from '../services/api-availability.service';
import { SplitzService } from '../services/splitz.service';
import { TokenRefreshService } from '../services/token-refresh.service';

const USER = `${environment.apiBaseUrl}/api/User`;
const ANN = { userId: 7, name: 'Ann Lee', email: 'ann@example.com', createdAt: '2026-01-15T12:00:00', hasPassword: true };
const LOST = new ProgressEvent('error');

// The page inside the real layout and routes
describe('profile page', () => {
  let fixture: ComponentFixture<unknown>;
  let http: HttpTestingController;
  let show: jasmine.Spy;
  let page: HTMLElement;

  async function open(profile: object | null = ANN): Promise<void> {
    localStorage.setItem('userId', '7');
    localStorage.setItem('userName', 'Old Name');
    localStorage.setItem('token', 'old');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(), provideRouter(routes)]
    });
    spyOn(TestBed.inject(TokenRefreshService), 'startAutoRefresh');
    show = spyOn(TestBed.inject(SplitzService), 'show');
    http = TestBed.inject(HttpTestingController);
    const harness = await RouterTestingHarness.create('/profile');
    fixture = harness.fixture;
    page = fixture.nativeElement;
    // The sidebar's request
    http.expectOne(environment.apiBaseUrl + environment.endpoints.DASHBOARD).flush({ userId: 7, userName: 'Old Name', groupWiseSummary: [] });
    if (profile) {
      http.expectOne(`${USER}/me`).flush(profile);
      fixture.detectChanges();
    }
  }

  const refresh = () => fixture.detectChanges();
  const field = (id: string) => page.querySelector<HTMLInputElement>(`#${id}`)!;
  const type = (id: string, value: string) => {
    field(id).value = value;
    field(id).dispatchEvent(new Event('input'));
  };
  const dialog = () => page.querySelector('dialog')!;
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => b.textContent!.trim() === label)!;
  const submitForm = (id: string) => {
    field(id).form!.dispatchEvent(new Event('submit')); // also what Enter does, whatever the button's state
    refresh();
  };
  const alert = () => page.querySelector('[role=alert]')?.textContent?.trim();
  const sidebar = () => page.querySelector('.sidebar a[href="/profile"]')!.textContent!;
  const refuse = (url: string, body: object, status = 400) => {
    http.expectOne(url).flush(body, { status, statusText: 'Refused' });
    refresh();
  };

  beforeEach(() => localStorage.clear());
  afterEach(() => {
    http.verify();
    localStorage.clear();
  });

  it('shows the name, the read-only email and since when', async () => {
    await open();
    expect(field('name').value).toBe('Ann Lee');
    expect(field('email').value).toBe('ann@example.com');
    expect(field('email').readOnly).toBeTrue();
    expect(page.textContent).toContain('Member since Jan 15, 2026');
  });

  it('is reachable from the sidebar and from the bottom bar', async () => {
    await open();
    expect(sidebar()).toContain('Ann Lee');
    expect(page.querySelector('.mobile-bottom-nav a[href="/profile"]')!.textContent!.trim()).toBe('Account');
  });

  for (const state of ['loading', 'failed', 'shown']) {
    it(`logs out, also while the profile is ${state}`, async () => {
      await open(state === 'shown' ? ANN : null);
      if (state === 'failed') refuse(`${USER}/me`, {}, 500);
      button('Log out').click();
      http.match(`${USER}/me`);
      http.expectOne(`${environment.apiBaseUrl}${environment.endpoints.LOGOUT}`).flush({});
      await fixture.whenStable();
      expect(TestBed.inject(Router).url).toBe('/welcome');
      expect(localStorage.getItem('userId')).toBeNull();
      expect(localStorage.getItem('token')).toBeNull();
    });
  }

  it('offers to try again when loading fails, without the whole-page error', async () => {
    await open(null);
    refuse(`${USER}/me`, {}, 500);
    expect(alert()).toBe('Could not load your profile. Please try again.');
    expect((TestBed.inject(ApiAvailabilityService) as any).apiStatusSubject.value.isAvailable).toBeTrue();
    button('Try again').click();
    refresh();
    http.expectOne(`${USER}/me`).flush(ANN);
    refresh();
    expect(field('name').value).toBe('Ann Lee');
  });

  describe('name', () => {
    it('is saved once and shown everywhere at once', async () => {
      await open();
      type('name', '  Ann Smith ');
      submitForm('name');
      submitForm('name');
      expect(button('Saving...').disabled).toBeTrue();
      const sent = http.expectOne(`${USER}/me`);
      expect([sent.request.method, sent.request.body]).toEqual(['PUT', { name: 'Ann Smith' }]);
      sent.flush({ ...ANN, name: 'Ann Smith' });
      refresh();
      expect(sidebar()).toContain('Ann Smith');
      expect(localStorage.getItem('userName')).toBe('Ann Smith');
      expect(show).toHaveBeenCalledOnceWith('Name updated', 'success');
      expect(button('Save name').disabled).toBeFalse();
    });

    for (const name of ['José', "O'Brien", 'Ann-Marie 2', 'A', 'अनु', 'a'.repeat(100), ` ${'a'.repeat(100)} `]) {
      it(`"${name.slice(0, 12)}" (${name.length}) is saved`, async () => {
        await open();
        type('name', name);
        submitForm('name');
        const sent = http.expectOne(`${USER}/me`);
        expect(sent.request.body).toEqual({ name: name.trim() });
        sent.flush({ ...ANN, name: name.trim() });
      });
    }

    for (const name of ['', '   ', 'a'.repeat(101)]) {
      it(`"${name.slice(0, 10)}" (${name.length}) is not sent`, async () => {
        await open();
        type('name', name);
        submitForm('name');
        expect(page.querySelector('#name-error')!.textContent).toContain('Enter a name of at most 100 characters');
      });
    }

    it('keeps what was typed when it cannot be saved', async () => {
      await open();
      type('name', 'Ann Smith');
      submitForm('name');
      http.expectOne(`${USER}/me`).error(LOST);
      refresh();
      expect(alert()).toBe('Could not save your name. Please try again.');
      expect(field('name').value).toBe('Ann Smith');
      expect(sidebar()).toContain('Ann Lee');
      expect(button('Save name').disabled).toBeFalse();
    });

    it('says so when offline', async () => {
      await open();
      spyOnProperty(navigator, 'onLine').and.returnValue(false);
      submitForm('name');
      http.expectOne(`${USER}/me`).error(LOST);
      refresh();
      expect(alert()).toBe('You are offline. Try again when you are connected.');
    });
  });

  describe('password', () => {
    const fill = (current: string, next: string, repeat = next) => {
      type('currentPassword', current);
      type('newPassword', next);
      type('repeatPassword', repeat);
      submitForm('newPassword');
    };
    const URL = `${USER}/change-password`;

    it('is sent once; the new session replaces the old one and the fields are emptied', async () => {
      await open();
      fill('old-pass', 'new-password');
      submitForm('newPassword');
      expect(button('Saving...').disabled).toBeTrue();
      const [sent, ...more] = await sentRequests(http, URL);
      expect(more).toEqual([]);
      expect(sent.request.body).toEqual({ currentPassword: 'old-pass', newPassword: 'new-password' });
      sent.flush({ success: true, message: '', data: { id: 7, token: 'new' } });
      refresh();
      expect(TestBed.inject(SplitzService).getToken()).toBe('new');
      expect(TestBed.inject(TokenRefreshService).startAutoRefresh).toHaveBeenCalledTimes(1);
      expect(['currentPassword', 'newPassword', 'repeatPassword'].map(id => field(id).value)).toEqual(['', '', '']);
      expect(show.calls.mostRecent().args[1]).toBe('success');
      expect(TestBed.inject(Router).url).toBe('/profile');
      expect(JSON.stringify(localStorage) + JSON.stringify(sessionStorage)).not.toContain('new-password');
    });

    it('keeps the new session when the person left the page meanwhile', async () => {
      await open();
      fill('old-pass', 'new-password');
      await TestBed.inject(Router).navigateByUrl('/recent-activity');
      (await sentRequests(http, URL))[0].flush({ success: true, message: '', data: { id: 7, token: 'new' } });
      expect(localStorage.getItem('token')).toBe('new');
      http.match(() => true);
    });

    it('keeps what was typed and shows the reason of a refusal', async () => {
      await open();
      fill('wrong', 'new-password');
      (await sentRequests(http, URL))[0].flush({ success: false, message: 'Your current password is wrong.' }, { status: 400, statusText: 'Refused' });
      refresh();
      expect(alert()).toBe('Your current password is wrong.');
      expect(field('newPassword').value).toBe('new-password');
      expect(localStorage.getItem('token')).toBe('old');
      expect(button('Change password').disabled).toBeFalse();
    });

    for (const [why, args, id, message] of [
      ['too short', ['old-pass', '1234567'], 'newPassword', 'Use 8 to 128 characters'],
      ['too long', ['old-pass', 'x'.repeat(129)], 'newPassword', 'Use 8 to 128 characters'],
      ['not repeated', ['old-pass', 'new-password', 'new-passwort'], 'repeatPassword', 'Passwords do not match'],
      ['without the current one', ['', 'new-password'], 'currentPassword', 'Enter your current password']
    ] as [string, [string, string, string?], string, string][]) {
      it(`is not sent when ${why}`, async () => {
        await open();
        fill(...args);
        expect(page.querySelector(`#${id}-error`)!.textContent!.trim()).toBe(message);
        expect(field(id).getAttribute('aria-invalid')).toBe('true');
      });
    }

    it('states the rule and is ready for password managers', async () => {
      await open();
      expect(page.querySelector('#password-rule')!.textContent).toBe('8 to 128 characters');
      expect(['currentPassword', 'newPassword', 'repeatPassword'].map(id => [field(id).type, field(id).autocomplete]))
        .toEqual([['password', 'current-password'], ['password', 'new-password'], ['password', 'new-password']]);
      for (const input of page.querySelectorAll('input')) expect(input.hidden || input.labels!.length > 0).withContext(input.id).toBeTrue();
      page.querySelector<HTMLElement>('input[type=checkbox]')!.click();
      refresh();
      expect(field('newPassword').type).toBe('text');
    });

    it('cannot be changed by someone who signs in with Google', async () => {
      await open({ ...ANN, hasPassword: false });
      expect(field('currentPassword')).toBeNull();
      expect(page.textContent).toContain('You sign in with Google');
    });
  });

  describe('delete account', () => {
    const URL = `${USER}/delete-account`;
    const confirm = (value: string) => {
      button('Delete my account').click();
      type('confirmation', value);
      button('Delete account').click();
      refresh();
    };

    it('says what happens and sends nothing without the password', async () => {
      await open();
      expect(dialog().open).toBeFalse();
      confirm('');
      const escape = new Event('cancel', { cancelable: true });
      dialog().dispatchEvent(escape);
      expect(escape.defaultPrevented).withContext('Escape closes it').toBeFalse();
      expect(dialog().matches(':modal')).toBeTrue();
      for (const text of ['cannot be undone', 'name and email are removed', '"Deleted user"', 'balances are settled'])
        expect(dialog().textContent).toContain(text);
      expect(page.querySelector('#confirmation-error')!.textContent!.trim()).toBe('Enter your password');
    });

    for (const [who, hasPassword, value, body] of [
      ['the password', true, ' secret ', { password: ' secret ' }],
      ['the email of a Google account', false, ' ann@example.com ', { confirmEmail: 'ann@example.com' }]
    ] as const) {
      it(`sends ${who}, then signs out and goes to the welcome page with a message`, async () => {
        await open({ ...ANN, hasPassword });
        const stopRefresh = spyOn(TestBed.inject(TokenRefreshService), 'stopAutoRefresh').and.callThrough();
        confirm(value);
        const sent = http.expectOne(URL);
        expect(sent.request.body).toEqual(body);
        sent.flush({ success: true, message: 'Deleted' });
        await new Promise(resolve => setTimeout(resolve, 100));
        expect(TestBed.inject(Router).url).toBe('/welcome');
        expect(['userId', 'userName', 'token'].map(key => localStorage.getItem(key))).toEqual([null, null, null]);
        expect(show).toHaveBeenCalledOnceWith('Your account was deleted.', 'success', 5000);
        expect(stopRefresh).toHaveBeenCalled();
        http.verify(); // no refresh or logout request: the API has ended the session
      });
    }

    it('is sent once, and the dialog stays open meanwhile', async () => {
      await open();
      confirm('secret');
      submitForm('confirmation');
      button('Cancel').click();
      dialog().click(); // the backdrop
      dialog().querySelector<HTMLElement>('[aria-label=Close]')!.click();
      const escape = new Event('cancel', { cancelable: true });
      dialog().dispatchEvent(escape);
      expect(escape.defaultPrevented).toBeTrue();
      expect(dialog().getAttribute('closedby')).toBe('none');
      expect(dialog().open).toBeTrue();
      expect(button('Deleting...').disabled).toBeTrue();
      http.expectOne(URL).error(LOST);
      refresh();
      expect(alert()).toBe('Could not delete your account. Please try again.');
      expect(field('confirmation').value).toBe('secret');
      expect(localStorage.getItem('userId')).toBe('7');
    });

    it('leaves the focus alone when the person has gone to another page', async () => {
      await open();
      confirm('secret');
      field('confirmation').focus();
      submitForm('confirmation');
      await TestBed.inject(Router).navigateByUrl('/recent-activity');
      refresh();
      const before = document.activeElement;
      http.expectOne(URL).error(LOST);
      await new Promise(resolve => setTimeout(resolve, 20));
      expect(document.activeElement).toBe(before);
      http.match(() => true);
    });

    it('forgets the password when cancelled', async () => {
      await open();
      confirm('wrong');
      refuse(URL, { message: 'Wrong password.' });
      expect(alert()).toBe('Wrong password.');
      button('Cancel').click();
      await new Promise(resolve => setTimeout(resolve, 50)); // the close event
      refresh();
      expect(dialog().open).toBeFalse();
      expect(field('confirmation').value).toBe('');
      expect(alert()).toBeUndefined();
    });

    it('links the groups with open balances', async () => {
      await open();
      confirm('secret');
      refuse(URL, { message: 'Settle up first.', groups: [{ groupId: 3, name: 'Goa' }, { groupId: 4, name: 'Flat' }] }, 409);
      expect(alert()).toBe('Settle up first.');
      expect([...dialog().querySelectorAll('a')].map(a => [a.textContent, a.getAttribute('href')]))
        .toEqual([['Goa', '/group/7/3'], ['Flat', '/group/7/4']]);
      submitForm('confirmation');
      expect(dialog().querySelector('a')).toBeNull();
      http.expectOne(URL).error(LOST);
    });
  });

  // Answers without a message: the rate limit's plain text, an ended session's empty body, an unexpected error
  const FORMS = [
    { url: 'me', id: 'name', fallback: 'Could not save your name. Please try again.' },
    { url: 'change-password', id: 'newPassword', fallback: 'Could not change your password. Please try again.' },
    { url: 'delete-account', id: 'confirmation', fallback: 'Could not delete your account. Please try again.' }
  ];
  for (const { url, id, fallback } of FORMS) {
    for (const [status, body, message] of [
      [429, 'Too many requests. Please try again later.', 'Too many requests. Please try again later.'],
      [401, null, fallback],
      [500, { type: 'about:blank', title: 'An error occurred while processing your request.', status: 500 }, fallback]
    ] as const) {
      it(`${url}: a ${status} shows readable text and keeps what was typed`, async () => {
        await open();
        if (id === 'confirmation') button('Delete my account').click();
        for (const other of id === 'newPassword' ? ['currentPassword', 'newPassword', 'repeatPassword'] : [id]) type(other, 'typed-text');
        submitForm(id);
        const answer = async () => (await sentRequests(http, `${USER}/${url}`))[0].flush(body, { status, statusText: 'Refused' });
        await answer();
        if (status === 401) { // the access token is renewed first, once
          (await sentRequests(http, `${environment.apiBaseUrl}${environment.endpoints.REFRESH}`))[0].flush({ accessToken: 'renewed' });
          await answer();
        }
        refresh();
        expect(alert()).toBe(message);
        expect(field(id).value).toBe('typed-text');
        expect(field(id).disabled).toBeFalse();
        expect((TestBed.inject(ApiAvailabilityService) as any).apiStatusSubject.value.isAvailable).toBeTrue();
      });
    }
  }

  for (const width of [360, 768, 1280, 1920]) {
    it(`fits a ${width} px window`, async () => {
      await open({ ...ANN, name: 'A'.repeat(100), email: `${'long'.repeat(20)}@example.com` });
      const copy = renderAtWidth(page, width);
      try {
        expect(copy.body.scrollWidth).toBeLessThanOrEqual(width);
      } finally {
        copy.defaultView!.frameElement!.remove();
      }
    });
  }
});
