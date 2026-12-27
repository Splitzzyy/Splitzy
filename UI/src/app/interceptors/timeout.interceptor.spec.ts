import { HttpClient, HttpContext, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed, fakeAsync, tick } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { environment } from '../../environments/environment';
import { ApiAvailabilityService, FILLS_PAGE } from '../splitz/services/api-availability.service';
import { timeoutInterceptor } from './timeout.interceptor';

describe('timeoutInterceptor', () => {
  let client: HttpClient;
  let http: HttpTestingController;
  let down: jasmine.Spy;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(withInterceptors([timeoutInterceptor])), provideHttpClientTesting(), provideRouter([])] });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
    down = spyOn(TestBed.inject(ApiAvailabilityService), 'setApiUnavailable');
  });

  const context = new HttpContext().set(FILLS_PAGE, true);

  for (const [status, replaced] of [[400, false], [401, false], [403, false], [404, false], [409, false], [422, false], [429, false], [500, true], [503, true], [0, true]] as const) {
    it(`${replaced ? 'replaces' : 'keeps'} the page after ${status || 'no answer'}`, () => {
      client.get('/page', { context }).subscribe({ error: () => { } });
      const request = http.expectOne('/page');
      if (status) request.flush(null, { status, statusText: 'x' });
      else request.error(new ProgressEvent('error'));
      expect(down).toHaveBeenCalledTimes(replaced ? 1 : 0);
    });
  }

  for (const [method, seconds, url = '/data'] of [['GET', 10], ['POST', 30], ['PUT', 30], ['DELETE', 30], ['POST', 10, environment.endpoints.REFRESH]] as const) {
    it(`gives up a ${method} ${url} after ${seconds} seconds`, fakeAsync(() => {
      let failure = '';
      client.request(method, url).subscribe({ error: error => failure = error.name });
      tick(seconds * 1000 - 1);
      expect(failure).toBe('');
      tick(1);
      expect(failure).toBe('TimeoutError');
    }));
  }
});
