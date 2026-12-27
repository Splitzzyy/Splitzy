import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, Router } from '@angular/router';
import { of } from 'rxjs';
import { authInterceptor } from '../../interceptors/auth.interceptor';
import { timeoutInterceptor } from '../../interceptors/timeout.interceptor';
import { sentRequests } from '../../testing/http-testing';
import { LoginPageComponent } from '../login-page/login-page.component';
import { VerifyEmailComponent } from '../verify-email/verify-email.component';
import { environment } from '../../../environments/environment';
import { JwtDecoderService } from './jwt-decoder.service';
import { SplitzService } from './splitz.service';
import { TokenStorageService } from './token-storage.service';

/** The console can be read by browser extensions and recording scripts, and ends up in screenshots of bug reports. */
describe('The console', () => {
  const email = 'ananya@example.com';
  const password = 'correct-horse';
  const jwt = (name: string, payload = JSON.stringify({ exp: Math.floor(Date.now() / 1000) + 3600, email })) => `e30.${btoa(payload)}.${name}`;
  const oldToken = jwt('old-signature');
  const newToken = jwt('new-signature');
  const refused = { status: 401, statusText: 'Unauthorized' };
  const broken = { status: 500, statusText: 'Error' };
  const url = (endpoint: keyof typeof environment.endpoints) => `${environment.apiBaseUrl}${environment.endpoints[endpoint]}`;

  const levels = ['log', 'info', 'debug', 'warn', 'error'] as const;
  let http: HttpTestingController;
  let splitz: SplitzService;
  let printed: string[];

  const text = (value: any): string => value instanceof Error ? `${value.message} ${value.stack}`
    : typeof value === 'string' ? value : JSON.stringify(value, (_, inner) => inner instanceof Error ? text(inner) : inner);
  const expectNoSecrets = () => {
    for (const secret of ['old-signature', 'new-signature', btoa('{"exp"').slice(0, 8), email, password]) {
      expect(printed.filter(line => line.includes(secret))).withContext(secret).toEqual([]);
    }
  };

  beforeEach(() => {
    localStorage.clear();
    printed = [];
    for (const level of levels) spyOn(console, level).and.callFake((...values: any[]) => { printed.push(values.map(text).join(' ')); });
    spyOnProperty(navigator, 'onLine').and.returnValue(false); // a failed refresh isn't tried again
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([timeoutInterceptor, authInterceptor])),
        provideHttpClientTesting(),
        { provide: Router, useValue: jasmine.createSpyObj('Router', ['navigate', 'navigateByUrl']) },
        { provide: ActivatedRoute, useValue: { queryParams: of({ token: 'link-token' }) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    splitz = TestBed.inject(SplitzService);
  });

  afterEach(() => {
    splitz.clearLocalSession();
    http.verify();
    localStorage.clear();
  });

  it('shows nothing of a refresh, nor of signing out', async () => {
    TestBed.inject(TokenStorageService).setToken(oldToken);
    TestBed.inject(HttpClient).get('/api/a').subscribe();
    http.expectOne('/api/a').flush({}, refused);
    (await sentRequests(http, url('REFRESH')))[0].flush({ accessToken: newToken });
    http.expectOne('/api/a').flush({});
    splitz.logout();
    http.expectOne(url('LOGOUT')).flush({});

    expect(printed).toEqual([]);
  });

  it('shows no token when a refresh fails', async () => {
    for (const failure of [refused, broken]) {
      TestBed.inject(TokenStorageService).setToken(oldToken);
      TestBed.inject(HttpClient).get('/api/a').subscribe({ error: () => { } });
      http.expectOne('/api/a').flush({}, refused);
      (await sentRequests(http, url('REFRESH')))[0].flush({ accessToken: newToken, email }, failure);
    }

    expectNoSecrets();
    expect(printed).toContain('Token refresh failed with status 500'); // still enough to find the cause
  });

  it('shows nothing of signing in with a password', () => {
    const page = TestBed.createComponent(LoginPageComponent).componentInstance;
    page.loginForm.setValue({ email, password });
    page.onSubmit();
    http.expectOne(url('LOGIN')).flush({ message: `No account ${email}` }, refused);
    page.onSubmit();
    http.expectOne(url('LOGIN')).flush({ success: true, data: { id: 7, token: newToken } });

    expect(splitz.getToken()).toBe(newToken);
    expect(printed).toEqual([]);
  });

  it('shows no token and no email when signing in with Google fails', () => {
    splitz.handleGoogleSignIn({ credential: oldToken });
    http.expectOne(url('GOOGLELOGIN')).flush({ message: `No account ${email}`, token: oldToken }, broken);
    splitz.handleGoogleSignIn({ credential: jwt('old-signature', email) }); // not JSON: the parser's error quotes it

    expectNoSecrets();
    expect(printed.length).toBe(2);
  });

  it('shows no token and no email when another request fails', () => {
    splitz.logout();
    http.expectOne(url('LOGOUT')).flush({ email, token: oldToken }, broken);
    TestBed.createComponent(VerifyEmailComponent).componentInstance.ngOnInit();
    http.expectOne(url('VERIFY_EMAIL')).flush({ message: `${email} is unknown`, token: oldToken }, broken);
    expect(TestBed.inject(JwtDecoderService).decode(jwt('old-signature', email))).toBeNull();

    expectNoSecrets();
    expect(printed.length).toBe(3);
  });
});
