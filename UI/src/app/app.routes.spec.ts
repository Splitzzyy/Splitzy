import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../environments/environment';
import { routes } from './app.routes';
import { authInterceptor } from './interceptors/auth.interceptor';
import { GroupsComponent } from './splitz/dashboard/groups/groups.component';
import { SplitzService } from './splitz/services/splitz.service';
import { GoogleScript } from './splitz/signed-out/google-sign-in.component';
import { savePendingInvite } from './splitz/utils/pending-invite.util';
import { until } from './testing/http-testing';
import { By } from '@angular/platform-browser';

// Opening or reloading an address, with the real routes
describe('routes', () => {
  const INVITE = 'abcdefghijklmnopqrs_-1';
  const open = async (url: string, signedIn = true) => {
    localStorage.clear();
    if (signedIn) {
      localStorage.setItem('userId', '7');
      localStorage.setItem('token', 'x');
    }
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(), provideRouter(routes)]
    });
    spyOn(TestBed.inject(GoogleScript), 'load').and.returnValue(new Promise(() => { })); // it never arrives
    const harness = await RouterTestingHarness.create(url);
    await harness.fixture.whenStable();
    return harness;
  };
  const url = () => TestBed.inject(Router).url;

  afterEach(() => localStorage.clear());

  for (const [address, expected] of [
    ['/dashboard', '/dashboard'], ['/all-groups', '/all-groups'], ['/recent-activity', '/recent-activity'], ['/profile', '/profile'],
    ['/group/7/5', '/group/7/5'], [`/join/${INVITE}`, `/join/${INVITE}`], ['/', '/dashboard'], ['/no-such-page', '/dashboard']
  ]) {
    it(`signed in, ${address} shows ${expected}`, async () => {
      await open(address);
      expect(url()).toBe(expected);
    });
  }

  for (const [address, expected] of [
    ['/', '/welcome'], ['/group/7/5', '/welcome'], ['/all-groups', '/welcome'], ['/profile', '/welcome'], ['/no-such-page', '/welcome'], [`/join/${INVITE}`, `/join/${INVITE}`]
  ]) {
    it(`signed out, ${address} shows ${expected}`, async () => {
      await open(address, false);
      expect(url()).toBe(expected);
      TestBed.inject(HttpTestingController).verify(); // nothing is asked for without a session
    });
  }

  for (const [invite, expected] of [[null, '/dashboard'], [INVITE, `/join/${INVITE}`]]) {
    it(`goes to ${expected} after signing in`, async () => {
      await open('/login', false);
      if (invite) savePendingInvite(invite);
      const splitz = TestBed.inject(SplitzService);
      splitz.setUserId(7);
      splitz.setToken('x');
      splitz.redirectToDashboard(); // login and Google login both end here
      await until(() => url() === expected, 2000);
    });
  }

  for (const [address, status] of [['/group/7/5', 403], ['/group/7/5', 404], ['/group/7/99999999999', 400], ['/group/7/x', null]] as const) {
    it(`says so for ${address}, answered with ${status}, and leads home`, async () => {
      const { fixture } = await open(address);
      const http = TestBed.inject(HttpTestingController);
      if (status) http.expectOne(r => r.url.includes(environment.endpoints.GROUP)).flush(null, { status, statusText: 'No' });
      await fixture.whenStable();
      fixture.detectChanges();
      const page = fixture.nativeElement.querySelector('app-groups') as HTMLElement;
      expect(page.querySelector('[role=alert]')!.textContent).toBe("We can't find that groupIt was deleted, or you're no longer a member.");
      expect(url()).toBe(address);
      const before = history.length;
      page.querySelector('a')!.click();
      await until(() => url() === '/dashboard', 2000);
      expect(history.length).withContext('Back does not lead there again').toBe(before);
      http.expectNone(r => r.url.includes(environment.endpoints.GROUP));
    });
  }

  it('shows the group page as the signed-in person, whoever the link came from', async () => {
    const harness = await open('/group/99/5');
    const page: GroupsComponent = harness.fixture.debugElement.query(By.directive(GroupsComponent)).componentInstance;
    expect(page.userId).toBe('7');
    TestBed.inject(HttpTestingController).expectOne(`${environment.apiBaseUrl}${environment.endpoints.GROUP}/5`);
  });
});
