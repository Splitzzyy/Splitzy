import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { TokenRefreshService } from './token-refresh.service';
import { TokenStorageService } from './token-storage.service';
import { JwtDecoderService } from './jwt-decoder.service';
import { timeoutInterceptor } from '../../interceptors/timeout.interceptor';
import { environment } from '../../../environments/environment';
import { sentRequests, until } from '../../testing/http-testing';

describe('TokenRefreshService', () => {
  const url = `${environment.apiBaseUrl}${environment.endpoints.REFRESH}`;
  let service: TokenRefreshService;
  let http: HttpTestingController;
  let storage: jasmine.SpyObj<TokenStorageService>;
  let token: string | null;
  const pending = () => http.match(url);

  beforeEach(() => {
    token = 'old';
    storage = jasmine.createSpyObj('TokenStorageService', ['getToken', 'setToken', 'clearTokenAndCookies']);
    storage.getToken.and.callFake(() => token);
    storage.setToken.and.callFake((t: string) => (token = t));
    const jwt = jasmine.createSpyObj('JwtDecoderService', ['isTokenExpired', 'getTimeUntilExpiration', 'getExpiration']);
    jwt.isTokenExpired.and.callFake((t: string) => t === 'old');
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([timeoutInterceptor])),
        provideHttpClientTesting(),
        { provide: TokenStorageService, useValue: storage },
        { provide: JwtDecoderService, useValue: jwt },
        { provide: Router, useValue: jasmine.createSpyObj('Router', ['navigate']) },
      ],
    });
    service = TestBed.inject(TokenRefreshService);
    http = TestBed.inject(HttpTestingController);
  });

  let releaseOtherTab: (() => void) | undefined;
  afterEach(() => {
    releaseOtherTab?.();
    releaseOtherTab = undefined;
    http.verify();
  });

  it('shares one refresh between parallel callers', async () => {
    const tokens: string[] = [];
    for (let i = 0; i < 3; i++) service.refreshTokenManually().subscribe(r => tokens.push(r.accessToken));

    const requests = await sentRequests(http, url);
    expect(requests.length).toBe(1);
    requests[0].flush({ accessToken: 'new' });

    expect(tokens).toEqual(['new', 'new', 'new']);
    expect(token).toBe('new');
  });

  it('starts a new refresh once the previous one has finished', async () => {
    let first = '';
    service.refreshTokenManually().subscribe(r => (first = r.accessToken));
    (await sentRequests(http, url))[0].flush({ accessToken: 'first' });
    await until(() => first === 'first');

    token = 'old'; // the new token expired meanwhile
    let second = '';
    service.refreshTokenManually().subscribe(r => (second = r.accessToken));
    (await sentRequests(http, url))[0].flush({ accessToken: 'second' });

    expect(second).toBe('second');
  });

  it('logs out once, completely, when the shared refresh is rejected', async () => {
    localStorage.setItem('userId', '7');
    const statuses: number[] = [];
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });

    const requests = await sentRequests(http, url);
    expect(requests.length).toBe(1);
    requests[0].flush('Invalid refresh token', { status: 401, statusText: 'Unauthorized' });

    expect(statuses).toEqual([401, 401]);
    expect(storage.clearTokenAndCookies).toHaveBeenCalledTimes(1);
    expect(localStorage.getItem('userId')).toBeNull();
    expect((TestBed.inject(Router).navigate as jasmine.Spy).calls.allArgs()).toEqual([[['/welcome']]]);
  });

  it('does not log out when the connection is lost during a refresh', async () => {
    let status: number | undefined;
    service.refreshTokenManually().subscribe({ error: e => (status = e.status) });
    const [request] = await sentRequests(http, url);
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    request.error(new ProgressEvent('error'));

    expect(status).toBe(0);
    expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
  });

  // Fake clock; without Web Locks, which are granted asynchronously by the browser and have their own specs below
  describe('automatic refresh', () => {
    const period = environment.REFRESH_BEFORE_EXPIRY;
    let jwt: jasmine.SpyObj<JwtDecoderService>;
    let onLine: jasmine.Spy;

    beforeEach(() => {
      jasmine.clock().install();
      spyOnProperty(navigator, 'locks').and.returnValue(undefined as any);
      onLine = spyOnProperty(navigator, 'onLine').and.returnValue(true);
      jwt = TestBed.inject(JwtDecoderService) as jasmine.SpyObj<JwtDecoderService>;
      jwt.getTimeUntilExpiration.and.returnValue(period + 1000); // the first refresh is due in 1 s
    });

    afterEach(() => {
      service.stopAutoRefresh();
      jasmine.clock().uninstall();
    });

    it('skips refreshes while offline and does the next one once back online', () => {
      onLine.and.returnValue(false);
      service.startAutoRefresh();
      jasmine.clock().tick(1000 + 3 * period);
      expect(pending().length).toBe(0);

      onLine.and.returnValue(true);
      jasmine.clock().tick(period);
      http.expectOne(url).flush({ accessToken: 'new' });
      expect(token).toBe('new');
      expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
    });

    it('goes on after a refresh that lost the connection', () => {
      service.startAutoRefresh();
      jasmine.clock().tick(1000);
      onLine.and.returnValue(false);
      http.expectOne(url).error(new ProgressEvent('error'));
      onLine.and.returnValue(true);

      jasmine.clock().tick(period);
      http.expectOne(url).flush({ accessToken: 'new' });
      expect(token).toBe('new');
    });

    // The browser says "online" on a captive portal, with a broken DNS or while the API restarts
    const failures: Record<string, (request: TestRequest) => void> = {
      'no answer': request => request.error(new ProgressEvent('error')),
      'a 503': request => request.flush('down', { status: 503, statusText: 'Unavailable' }),
      'a timeout': () => jasmine.clock().tick(10000),
    };
    /** The next request, and how long it took to come. */
    const next = () => {
      for (let waited = 0; waited <= period; waited += 1000) {
        const [request] = pending();
        if (request) return { request, waited };
        jasmine.clock().tick(1000);
      }
      return fail('no further refresh') as never;
    };
    for (const [name, failWith] of Object.entries(failures)) {
      it(`stays signed in and goes on after ${name}, also when every retry fails`, () => {
        service.startAutoRefresh();
        for (let round = 1; round <= 2; round++) {
          failWith(next().request);
          for (let retry = 1; retry <= 3; retry++) { // in every round
            const { request, waited } = next();
            expect(waited).toBe(2000);
            failWith(request);
          }
          expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
        }
        const { request, waited } = next();
        expect(waited).withContext('the next tick, not a fourth retry').toBeGreaterThan(2000);
        request.flush({ accessToken: 'new' });
        expect(token).toBe('new');
      });
    }

    it('stops, signed out, when the refresh is rejected', () => {
      service.startAutoRefresh();
      jasmine.clock().tick(1000);
      http.expectOne(url).flush('no', { status: 403, statusText: 'Forbidden' });

      jasmine.clock().tick(3 * period);
      expect(pending().length).toBe(0);
      expect(storage.clearTokenAndCookies).toHaveBeenCalledTimes(1);
    });

    it('refreshes at once on reconnecting when the token is due, and only then', () => {
      jwt.getTimeUntilExpiration.and.returnValue(100 * period);
      service.startAutoRefresh();
      token = 'still-valid';
      window.dispatchEvent(new Event('online'));
      expect(pending().length).withContext('a valid token is not rotated').toBe(0);

      token = 'old';
      window.dispatchEvent(new Event('online'));
      window.dispatchEvent(new Event('online'));
      http.expectOne(url).flush({ accessToken: 'new' });
      expect(token).toBe('new');

      token = 'old';
      service.stopAutoRefresh();
      window.dispatchEvent(new Event('online'));
      expect(pending().length).withContext('stopped').toBe(0);
    });
  });

  it('waits for another tab and reuses the token it stored, without sending the cookie', async () => {
    let otherTabDone!: () => void;
    let otherTabHolds = false;
    navigator.locks.request('splitzy-token-refresh', () => {
      otherTabHolds = true;
      return new Promise<void>(resolve => (otherTabDone = releaseOtherTab = resolve));
    });
    await until(() => otherTabHolds);

    let received = '';
    service.refreshTokenManually().subscribe(r => (received = r.accessToken));
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(pending().length).withContext('no refresh while the other tab holds the lock').toBe(0);

    token = 'fresh-from-other-tab';
    otherTabDone();
    await until(() => received !== '');

    expect(received).toBe('fresh-from-other-tab');
    expect(pending().length).toBe(0);
  });

  it('reuses a token another tab stored before the failed request asked to refresh', async () => {
    token = 'fresh-from-other-tab'; // stored before this tab's request came back with 401 for 'old'
    let received = '';

    service.refreshTokenManually('old').subscribe(r => (received = r.accessToken));
    await until(() => received !== '');

    expect(received).toBe('fresh-from-other-tab');
    expect(pending().length).withContext('no rotation needed').toBe(0);
  });

  it('keeps retrying transient failures over the app lifetime', async () => {
    // Four refreshes over time, each hitting one 500 before succeeding: the retry budget is per refresh
    for (let round = 1; round <= 4; round++) {
      token = 'old';
      let received = '';
      service.refreshTokenManually().subscribe({ next: r => (received = r.accessToken), error: () => (received = 'error') });
      (await sentRequests(http, url))[0].flush('down', { status: 500, statusText: 'Server Error' });
      (await sentRequests(http, url, 3000))[0].flush({ accessToken: `t${round}` });
      await until(() => received !== '');
      expect(received).withContext(`round ${round}`).toBe(`t${round}`);
    }
    expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
  }, 20000);

  it('refreshes itself after waiting when the other tab stored nothing new', async () => {
    let otherTabDone!: () => void;
    let otherTabHolds = false;
    navigator.locks.request('splitzy-token-refresh', () => {
      otherTabHolds = true;
      return new Promise<void>(resolve => (otherTabDone = releaseOtherTab = resolve));
    });
    await until(() => otherTabHolds);

    let received = '';
    service.refreshTokenManually().subscribe(r => (received = r.accessToken));
    otherTabDone();

    (await sentRequests(http, url))[0].flush({ accessToken: 'new' });
    expect(received).toBe('new');
  });
});
