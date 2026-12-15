import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { TestBed } from '@angular/core/testing';

import { SplitzService } from './services/splitz.service';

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
