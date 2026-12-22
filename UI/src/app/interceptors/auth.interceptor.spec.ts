import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { authInterceptor } from './auth.interceptor';
import { TokenStorageService } from '../splitz/services/token-storage.service';
import { SplitzService } from '../splitz/services/splitz.service';
import { ApiAvailabilityService } from '../splitz/services/api-availability.service';
import { environment } from '../../environments/environment';
import { sentRequests } from '../testing/http-testing';

describe('authInterceptor', () => {
  const refreshUrl = `${environment.apiBaseUrl}${environment.endpoints.REFRESH}`;
  let client: HttpClient;
  let http: HttpTestingController;
  let splitz: jasmine.SpyObj<SplitzService>;
  let token = 'old';

  beforeEach(() => {
    token = 'old';
    const storage = jasmine.createSpyObj('TokenStorageService', ['getToken', 'setToken', 'clearTokenAndCookies']);
    storage.getToken.and.callFake(() => token);
    storage.setToken.and.callFake((t: string) => (token = t));
    splitz = jasmine.createSpyObj('SplitzService', ['logout']);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: TokenStorageService, useValue: storage },
        { provide: SplitzService, useValue: splitz },
        { provide: ApiAvailabilityService, useValue: jasmine.createSpyObj('ApiAvailabilityService', ['isExcludedEndpoint', 'setApiUnavailable']) },
        { provide: Router, useValue: jasmine.createSpyObj('Router', ['navigate']) },
      ],
    });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('refreshes once for parallel 401s and retries every request with the new token', async () => {
    const results: string[] = [];
    client.get<string>('/api/a').subscribe(r => results.push(r));
    client.get<string>('/api/b').subscribe(r => results.push(r));

    http.expectOne('/api/a').flush('expired', { status: 401, statusText: 'Unauthorized' });
    http.expectOne('/api/b').flush('expired', { status: 401, statusText: 'Unauthorized' });
    const refreshes = await sentRequests(http, refreshUrl);
    expect(refreshes.length).toBe(1);
    refreshes[0].flush({ accessToken: 'new' });

    const retries = [http.expectOne('/api/a'), http.expectOne('/api/b')];
    retries.forEach(r => expect(r.request.headers.get('Authorization')).toBe('Bearer new'));
    retries[0].flush('a');
    retries[1].flush('b');

    expect(results).toEqual(['a', 'b']);
    expect(splitz.logout).not.toHaveBeenCalled();
  });

  it('stays signed in when the connection is lost while refreshing after a 401', async () => {
    let failed = false;
    client.post('/api/a', {}).subscribe({ error: () => (failed = true) });
    http.expectOne('/api/a').flush('expired', { status: 401, statusText: 'Unauthorized' });
    const [refresh] = await sentRequests(http, refreshUrl);
    spyOnProperty(navigator, 'onLine').and.returnValue(false);
    refresh.error(new ProgressEvent('error'));

    expect(failed).toBeTrue();
    expect(splitz.logout).not.toHaveBeenCalled();
  });
});
