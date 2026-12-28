import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { Observable } from 'rxjs';

import { SplitzService } from './services/splitz.service';
import { TokenRefreshService } from './services/token-refresh.service';

describe('SplitzService', () => {
  let service: SplitzService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    });
    service = TestBed.inject(SplitzService);
  });

  it('should be created', () => {
    expect(service).toBeTruthy();
  });

  describe('handleGoogleSignIn', () => {
    let http: HttpTestingController;
    let router: Router;
    let refresh: TokenRefreshService;
    beforeEach(() => {
      http = TestBed.inject(HttpTestingController);
      router = TestBed.inject(Router);
      refresh = TestBed.inject(TokenRefreshService);
      spyOn(router, 'navigateByUrl').and.resolveTo(true);
      spyOn(refresh, 'startAutoRefresh');
      localStorage.clear();
    });
    afterEach(() => {
      http.verify();
      localStorage.clear();
    });

    // base64url payload with a non-ASCII name, as Google sends it
    const b64url = (o: object) => btoa(String.fromCharCode(...new TextEncoder().encode(JSON.stringify(o))))
      .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    const credential = `h.${b64url({ email: 'zoe@example.com', name: 'Zoë', exp: 1, iat: 0 })}.s`;

    it('stores the Google profile, sends the ID token and signs in with the API session', () => {
      service.handleGoogleSignIn({ credential });

      const req = http.expectOne(r => r.url.endsWith('/api/Auth/google-login'));
      expect(req.request.body).toEqual({ idToken: credential });
      expect(localStorage.getItem('userEmail')).withContext('not before the API accepted it').toBeNull();

      req.flush({ success: true, data: { id: 7, token: 'api-token' } });

      expect(localStorage.getItem('userEmail')).toBe('zoe@example.com');
      expect(localStorage.getItem('userName')).toBe('Zoë');
      expect(localStorage.getItem('userId')).toBe('7');
      expect(service.getUserId()).toBe('7');
      expect(service.getToken()).toBe('api-token');
      expect(refresh.startAutoRefresh).toHaveBeenCalled();
      expect(router.navigateByUrl).toHaveBeenCalledWith('/dashboard', { replaceUrl: true });
    });

    it('shows why the API refused, and keeps nothing', () => {
      const show = spyOn(service, 'show');
      service.handleGoogleSignIn({ credential });

      http.expectOne(r => r.url.endsWith('/api/Auth/google-login'))
        .flush({ success: false, message: 'Google email not verified' }, { status: 401, statusText: 'Unauthorized' });

      expect(show).toHaveBeenCalledOnceWith('Google email not verified', 'error');
      expect(localStorage.getItem('userEmail')).toBeNull();
      expect(localStorage.getItem('userName')).toBeNull();
      expect(router.navigateByUrl).not.toHaveBeenCalled();
    });

    it('sends nothing for a malformed credential', () => {
      const show = spyOn(service, 'show');
      service.handleGoogleSignIn({ credential: 'not-a-jwt' });

      expect(show).toHaveBeenCalledOnceWith('Google sign-in failed. Please try again.', 'error');

      http.expectNone(r => r.url.endsWith('/api/Auth/google-login'));
      expect(localStorage.getItem('userEmail')).toBeNull();
    });
  });

  describe('changed$', () => {
    const changes: Record<string, () => Observable<unknown>> = {
      'adding an expense': () => service.onSaveExpense({ idempotencyKey: 'k' }),
      'editing an expense': () => service.onUpdateExpense({ idempotencyKey: 'k' }),
      'deleting an expense': () => service.onDeleteExpense(1),
      'settling up': () => service.onSettleExpense({ groupId: 1, paidByUserId: 1, paidToUserId: 2, amount: 1, idempotencyKey: 'k' }),
      'taking a payment back': () => service.onTakeBackSettlement(1),
      'creating a group': () => service.onCreateGroup({ idempotencyKey: 'k' }),
      'deleting a group': () => service.onDeleteGroup(1),
      'joining a group': () => service.joinGroup('t'),
      'leaving a group': () => service.leaveGroup(1),
      'renaming a group': () => service.renameGroup(1, { groupName: 'Goa', idempotencyKey: 'k' }),
      'adding members': () => service.onAddMemeber({ groupId: 1, userEmails: [] }),
      'removing a member': () => service.removeMember(1, 2)
    };
    for (const [name, send] of Object.entries(changes)) {
      it(`tells once about ${name}, before the answer is handled, and not when it fails`, () => {
        const events: string[] = [];
        service.changed$.subscribe(() => events.push('changed'));
        const http = TestBed.inject(HttpTestingController);

        send().subscribe({ error: () => events.push('failed') });
        http.expectOne(() => true).flush({}, { status: 400, statusText: 'Bad Request' });
        send().subscribe(() => events.push('answer'));
        http.expectOne(() => true).flush({});
        expect(events).toEqual(['failed', 'changed', 'answer']);
      });
    }
  });

  describe('supportsMultiplePayers', () => {
    let http: HttpTestingController;
    beforeEach(() => (http = TestBed.inject(HttpTestingController)));
    afterEach(() => http.verify());

    it('is true when the API says so, and asks only once', () => {
      const answers: boolean[] = [];
      service.supportsMultiplePayers().subscribe(s => answers.push(s));
      service.supportsMultiplePayers().subscribe(s => answers.push(s));

      http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')).flush({ multiplePayers: true });

      expect(answers).toEqual([true, true]);
    });

    it('is false on an older API without the endpoint', () => {
      let supported: boolean | undefined;
      service.supportsMultiplePayers().subscribe(s => (supported = s));

      http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')).flush('Not found', { status: 404, statusText: 'Not Found' });

      expect(supported).toBeFalse();
    });

    it('asks again after an error, and keeps an answer', () => {
      const answers: boolean[] = [];
      const ask = () => {
        service.supportsMultiplePayers().subscribe(s => answers.push(s));
        service.supportsDateAndNote().subscribe(s => answers.push(s));
      };
      const request = () => http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')); // one for both
      ask();
      request().flush(null, { status: 503, statusText: 'Service Unavailable' });
      expect(answers).toEqual([false, false]);
      ask();
      request().flush({ multiplePayers: true, expenseDateAndNote: true });
      ask(); // no request: verify() in afterEach
      expect(answers).toEqual([false, false, true, true, true, true]);
    });

    it('asks once for the date and the note too', () => {
      const answers: boolean[] = [];
      service.supportsMultiplePayers().subscribe(s => answers.push(s));
      service.supportsDateAndNote().subscribe(s => answers.push(s));
      http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')).flush({ expenseDateAndNote: true });
      expect(answers).toEqual([false, true]);
    });

    it('is false when the API does not report multiplePayers', () => {
      let supported: boolean | undefined;
      service.supportsMultiplePayers().subscribe(s => (supported = s));

      http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')).flush({});

      expect(supported).toBeFalse();
    });
  });
});
