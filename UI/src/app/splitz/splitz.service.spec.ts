import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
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
});
