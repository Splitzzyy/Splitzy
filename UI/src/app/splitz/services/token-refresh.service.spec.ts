import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { TokenRefreshService } from './token-refresh.service';
import { TokenStorageService } from './token-storage.service';
import { environment } from '../../../environments/environment';

describe('TokenRefreshService', () => {
  const url = `${environment.apiBaseUrl}${environment.endpoints.REFRESH}`;
  let service: TokenRefreshService;
  let http: HttpTestingController;
  let storage: jasmine.SpyObj<TokenStorageService>;

  beforeEach(() => {
    storage = jasmine.createSpyObj('TokenStorageService', ['getToken', 'setToken', 'clearTokenAndCookies']);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: TokenStorageService, useValue: storage },
        { provide: Router, useValue: jasmine.createSpyObj('Router', ['navigate']) },
      ],
    });
    service = TestBed.inject(TokenRefreshService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('shares one refresh between parallel callers', () => {
    const tokens: string[] = [];
    for (let i = 0; i < 3; i++) service.refreshTokenManually().subscribe(r => tokens.push(r.accessToken));

    http.expectOne(url).flush({ accessToken: 'new' });

    expect(tokens).toEqual(['new', 'new', 'new']);
  });

  it('starts a new refresh once the previous one has finished', () => {
    service.refreshTokenManually().subscribe();
    http.expectOne(url).flush({ accessToken: 'first' });

    let second = '';
    service.refreshTokenManually().subscribe(r => (second = r.accessToken));
    http.expectOne(url).flush({ accessToken: 'second' });

    expect(second).toBe('second');
  });

  it('logs out once when the shared refresh is rejected, then allows a new attempt', () => {
    const statuses: number[] = [];
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });
    service.refreshTokenManually().subscribe({ error: e => statuses.push(e.status) });

    http.expectOne(url).flush('Invalid refresh token', { status: 401, statusText: 'Unauthorized' });

    expect(statuses).toEqual([401, 401]);
    expect(storage.clearTokenAndCookies).toHaveBeenCalledTimes(1);

    service.refreshTokenManually().subscribe({ error: () => {} });
    http.expectOne(url).flush('Invalid refresh token', { status: 401, statusText: 'Unauthorized' });
  });
});
