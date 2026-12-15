import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { TokenRefreshService } from './token-refresh.service';
import { TokenStorageService } from './token-storage.service';
import { JwtDecoderService } from './jwt-decoder.service';
import { environment } from '../../../environments/environment';

/** Waits until the condition holds: the refresh runs inside a Web Lock, which is granted asynchronously. */
export async function until(condition: () => boolean): Promise<void> {
  for (let i = 0; i < 100 && !condition(); i++) await new Promise(resolve => setTimeout(resolve, 5));
  expect(condition()).withContext('condition not reached').toBeTrue();
}

/** Waits for the refresh requests to be sent and takes them (match() removes what it returns). */
export async function sentRequests(http: HttpTestingController, url: string): Promise<TestRequest[]> {
  const requests: TestRequest[] = [];
  await until(() => (requests.push(...http.match(url)), requests.length > 0));
  await new Promise(resolve => setTimeout(resolve, 20)); // let any duplicate arrive too
  requests.push(...http.match(url));
  return requests;
}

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
