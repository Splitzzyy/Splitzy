import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { TokenRefreshService } from './token-refresh.service';
import { TokenStorageService } from './token-storage.service';
import { JwtDecoderService } from './jwt-decoder.service';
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
        provideHttpClient(),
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

  it('logs out once when the shared refresh is rejected', async () => {
    const statuses: number[] = [];
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });

    const requests = await sentRequests(http, url);
    expect(requests.length).toBe(1);
    requests[0].flush('Invalid refresh token', { status: 401, statusText: 'Unauthorized' });

    expect(statuses).toEqual([401, 401]);
    expect(storage.clearTokenAndCookies).toHaveBeenCalledTimes(1);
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

  it('keeps refreshing automatically after a refresh that lost the connection', async () => {
    (TestBed.inject(JwtDecoderService) as jasmine.SpyObj<JwtDecoderService>).getTimeUntilExpiration.and.returnValue(1);
    (service as any).REFRESH_BEFORE_EXPIRY = 100; // also the interval of the timer

    service.startAutoRefresh();
    const [lost] = await sentRequests(http, url);
    const onLine = spyOnProperty(navigator, 'onLine').and.returnValue(false);
    lost.error(new ProgressEvent('error'));
    onLine.and.returnValue(true);

    const [next] = await sentRequests(http, url);
    service.stopAutoRefresh();
    next.flush({ accessToken: 'new' });
    expect(token).toBe('new');
    expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
  });

  it('skips the automatic refresh while offline and does it once back online', async () => {
    const jwt = TestBed.inject(JwtDecoderService) as jasmine.SpyObj<JwtDecoderService>;
    jwt.getTimeUntilExpiration.and.returnValue(1);
    (service as any).REFRESH_BEFORE_EXPIRY = 30; // also the interval of the timer
    const onLine = spyOnProperty(navigator, 'onLine').and.returnValue(false);

    service.startAutoRefresh();
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(pending().length).toBe(0);

    onLine.and.returnValue(true);
    const [request] = await sentRequests(http, url);
    service.stopAutoRefresh();
    request.flush({ accessToken: 'new' });
    expect(token).toBe('new');
    expect(storage.clearTokenAndCookies).not.toHaveBeenCalled();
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
