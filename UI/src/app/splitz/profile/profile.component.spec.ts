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

  async function open(profile: object | null = ANN, groupWiseSummary: object[] = []): Promise<void> {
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
    http.expectOne(environment.apiBaseUrl + environment.endpoints.DASHBOARD).flush({ userId: 7, userName: 'Old Name', groupWiseSummary });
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
  const dialog = () => page.querySelector('dialog')!; // only there while it is open
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => b.textContent!.trim() === label)!;
  const press = (label: string) => {
    button(label).click();
    refresh();
  };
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

  it('lets people choose the theme, and keeps it after logging out', async () => {
    await open();
    const choices = () => [...page.querySelectorAll('[aria-labelledby=theme-title] button')]
      .map(b => `${b.textContent!.trim()}${b.getAttribute('aria-pressed') === 'true' ? '*' : ''}`);
    expect(choices()).toEqual(['Device*', 'Light', 'Dark']);
    press('Dark');
    expect(choices()).toEqual(['Device', 'Light', 'Dark*']);
    expect(document.documentElement.dataset['theme']).toBe('dark');
    TestBed.inject(SplitzService).clearLocalSession();
    expect(localStorage.getItem('theme')).toBe('dark');
    press('Device');
    expect(localStorage.getItem('theme')).toBeNull();
  });

  it('stores no name when the profile arrives after logging out', async () => {
    await open(null);
    const request = http.expectOne(`${USER}/me`);
    TestBed.inject(SplitzService).clearLocalSession();
    if (!request.cancelled) request.flush(ANN);
    expect(localStorage.getItem('userName')).toBeNull();
  });

  it('shows the name, the read-only email and since when', async () => {
    await open();
    const line = (title: string) => page.querySelector(`[aria-labelledby=${title}-title]`)!;
    expect(line('name').textContent).toContain('Ann Lee');
    expect(line('email').textContent).toContain('ann@example.com');
    expect(line('email').querySelector('input, button')).toBeNull();
    expect(page.textContent).toContain('Member since 15 Jan 2026');
  });

  it('leads to the Android app, the terms and the privacy page', async () => {
    await open();
    expect([...page.querySelectorAll('nav[aria-label="About Splitzy"] a')].map(a => a.getAttribute('href'))).toEqual([
      'https://github.com/Splitzzyy/Splitzy/releases/latest', '/terms', '/privacy']);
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

  it('says what is wrong with a field once the press that left it has ended, in all three forms', async () => {
    await open();
    press('Change name');
    press('Change password');
    for (const [id, problem] of [['name', 'Enter a name of at most 100 characters'], ['currentPassword', 'Enter your current password'], ['confirmation', 'Enter your password']]) {
      if (id === 'confirmation') press('Delete my account');
      const error = () => { refresh(); return page.querySelector(`#${id}-error`)!.textContent!.trim(); };
      type(id, '');
      document.body.dispatchEvent(new Event('mousedown', { bubbles: true }));
      field(id).dispatchEvent(new Event('blur'));
      expect(error()).withContext(`${id}, during the press`).toBe('');
      document.body.dispatchEvent(new Event('mouseup', { bubbles: true }));
      expect(error()).withContext(id).toBe(problem);
    }
  });

  it('offers to try again when loading fails, without the whole-page error', async () => {
    await open(null);
    refuse(`${USER}/me`, {}, 500);
    expect(alert()).toBe('Could not load your profile. Please try again.');
    expect((TestBed.inject(ApiAvailabilityService) as any).apiStatusSubject.value.isAvailable).toBeTrue();
    button('Try again').click();
    refresh();
    http.expectOne(`${USER}/me`).flush(ANN);
    refresh();
    expect(page.querySelector('h1')!.textContent).toBe('Ann Lee');
  });

  describe('name', () => {
    it('is saved once and shown everywhere at once', async () => {
      await open();
      press('Change name');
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
      expect(field('name')).withContext('the form is closed').toBeNull();
      expect(page.querySelector('[aria-labelledby=name-title] p')!.textContent).toBe('Ann Smith');
    });

    it('is forgotten with Cancel, and the focus goes along', async () => {
      await open();
      button('Change name').focus();
      press('Change name');
      expect(document.activeElement).toBe(field('name'));
      type('name', '');
      submitForm('name');
      expect(field('name').getAttribute('aria-invalid')).toBe('true');
      button('Cancel').focus();
      press('Cancel');
      expect(document.activeElement).toBe(button('Change name'));
      press('Change name');
      expect(field('name').value).toBe('Ann Lee');
      expect(field('name').getAttribute('aria-invalid')).toBe('false');
    });

    it('can be saved once it is changed', async () => {
      await open();
      press('Change name');
      for (const [name, disabled] of [['Ann Lee', true], ['Ann Lee ', true], ['Ann L', false], ['Ann Lee', true]] as const) {
        type('name', name);
        refresh();
        expect(button('Save name').disabled).withContext(name).toBe(disabled);
      }
    });

    for (const name of ['José', "O'Brien", 'Ann-Marie 2', 'A', 'अनु', 'a'.repeat(100), ` ${'a'.repeat(100)} `]) {
      it(`"${name.slice(0, 12)}" (${name.length}) is saved`, async () => {
        await open();
        press('Change name');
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
        press('Change name');
        type('name', name);
        submitForm('name');
        expect(page.querySelector('#name-error')!.textContent).toContain('Enter a name of at most 100 characters');
      });
    }

    it('keeps what was typed when it cannot be saved', async () => {
      await open();
      press('Change name');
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
      press('Change name');
      spyOnProperty(navigator, 'onLine').and.returnValue(false);
      submitForm('name');
      http.expectOne(`${USER}/me`).error(LOST);
      refresh();
      expect(alert()).toBe('You are offline. Try again when you are connected.');
    });
  });

  describe('password', () => {
    const fill = (current: string, next: string, repeat = next) => {
      press('Change password');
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
      expect(field('newPassword')).toBeNull();
      press('Change password');
      expect(['currentPassword', 'newPassword', 'repeatPassword'].map(id => field(id).value)).toEqual(['', '', '']);
      expect(show.calls.mostRecent().args[1]).toBe('success');
      expect(TestBed.inject(Router).url).toBe('/profile');
      expect(JSON.stringify(localStorage) + JSON.stringify(sessionStorage)).not.toContain('new-password');
    });

    it('keeps the new session and says so when the person left the page meanwhile', async () => {
      await open();
      fill('old-pass', 'new-password');
      await TestBed.inject(Router).navigateByUrl('/recent-activity');
      (await sentRequests(http, URL))[0].flush({ success: true, message: '', data: { id: 7, token: 'new' } });
      expect(localStorage.getItem('token')).toBe('new');
      expect(show.calls.mostRecent()?.args[0]).toBe('Password changed. Your other devices are signed out.');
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
      expect(button('Save password').disabled).toBeFalse();
    });

    it('is forgotten with Cancel, and the focus goes along', async () => {
      await open();
      button('Change password').focus();
      press('Change password');
      expect(document.activeElement).toBe(field('currentPassword'));
      type('currentPassword', 'typed-text');
      submitForm('newPassword');
      expect(field('newPassword').getAttribute('aria-invalid')).toBe('true');
      button('Cancel').focus();
      press('Cancel');
      expect(document.activeElement).toBe(button('Change password'));
      press('Change password');
      expect(field('currentPassword').value).toBe('');
      expect(field('newPassword').getAttribute('aria-invalid')).toBe('false');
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
      press('Change password');
      expect(page.querySelector('#password-rule')!.textContent).toBe('8 to 128 characters. Your other devices are signed out.');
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
      press('Delete my account');
      type('confirmation', value);
      press('Delete account');
    };

    it('says what happens and sends nothing without the password', async () => {
      await open();
      expect(dialog()).toBeNull();
      expect(page.textContent).toContain('Settle all your balances first.');
      confirm('');
      const escape = new Event('cancel', { cancelable: true });
      dialog().dispatchEvent(escape);
      expect(escape.defaultPrevented).withContext('Escape closes it').toBeFalse();
      expect(dialog().matches(':modal')).toBeTrue();
      for (const text of ["can't be undone", 'name and email are removed', '"Deleted user"'])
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
      button('Keep my account').click();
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
      button('Keep my account').click();
      await new Promise(resolve => setTimeout(resolve, 50)); // the close event
      refresh();
      expect(dialog()).toBeNull();
      press('Delete my account');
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

    for (const hasPassword of [true, false]) {
      it(`${hasPassword ? 'with a password' : 'with Google'}: open balances are listed first, and nothing can be sent`, async () => {
        await open({ ...ANN, hasPassword }, [
          { groupId: 3, groupName: 'Goa trip', netBalance: 5950 }, { groupId: 4, groupName: 'Office', netBalance: 0 }, { groupId: 5, groupName: 'Flat 302', netBalance: -2180.5 }
        ]);
        press('Delete my account');
        expect(dialog().querySelector('h3')!.textContent).toBe('Settle these groups first');
        expect([...dialog().querySelectorAll('a')].map(a => [a.innerText.replace(/\s+/g, ' '), a.getAttribute('href')]))
          .toEqual([['Goa trip You get ₹5,950.00', '/group/7/3'], ['Flat 302 You owe ₹2,180.50', '/group/7/5']]);
        type('confirmation', hasPassword ? 'secret' : 'ann@example.com');
        refresh();
        expect(button('Delete account').disabled).toBeTrue();
        submitForm('confirmation');
        http.expectNone(URL);
      });
    }

    it('lets the API decide when the balances can\'t be loaded', async () => {
      await open(ANN, [{ groupId: 3, groupName: 'Goa trip', netBalance: 5950 }]);
      await TestBed.inject(Router).navigateByUrl('/recent-activity');
      await TestBed.inject(Router).navigateByUrl('/profile');
      refresh();
      http.match(r => r.url.endsWith('/recent'));
      http.expectOne(environment.apiBaseUrl + environment.endpoints.DASHBOARD).error(LOST); // asked again for this page
      http.expectOne(`${USER}/me`).flush(ANN);
      refresh();
      press('Delete my account');
      expect(dialog().querySelector('a')).toBeNull();
      expect(button('Delete account').disabled).toBeFalse();
    });

    it('sends nothing twice for a double click', async () => {
      await open();
      press('Delete my account');
      type('confirmation', 'secret');
      button('Delete account').click();
      button('Deleting...').click(); // busy at once, without waiting for the next change detection
      submitForm('confirmation');
      const sent = http.match(URL);
      expect(sent.length).toBe(1);
      sent[0].error(LOST);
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
        if (id === 'confirmation') press('Delete my account');
        if (id === 'newPassword') press('Change password');
        if (id === 'name') press('Change name');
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
