import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { TestBed } from '@angular/core/testing';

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

    it('is false when the API does not report multiplePayers', () => {
      let supported: boolean | undefined;
      service.supportsMultiplePayers().subscribe(s => (supported = s));

      http.expectOne(r => r.url.endsWith('/api/Expense/capabilities')).flush({});

      expect(supported).toBeFalse();
    });
  });
});
