import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { RouteReuseStrategy, provideRouter } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { AppComponent } from './app.component';
import { appConfig } from './app.config';
import { PageReuseStrategy } from './app.routes';
import { until } from './testing/http-testing';

describe('AppComponent', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [AppComponent],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])]
    }).compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(AppComponent);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('starts when the browser blocks IndexedDB', () => {
    spyOn(indexedDB, 'deleteDatabase').and.throwError(new DOMException('denied', 'SecurityError'));
    expect(() => TestBed.createComponent(AppComponent)).not.toThrow();
  });

  it('deletes the outbox older versions filled while offline, and sends nothing from it', async () => {
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const open = indexedDB.open('offline-db', 1);
      open.onupgradeneeded = () => open.result.createObjectStore('outbox', { keyPath: 'id' })
        .put({ id: '1', url: '/api/Expense/AddExpense', method: 'POST', body: {}, headers: {}, timestamp: 0 });
      open.onsuccess = () => resolve(open.result);
      open.onerror = () => reject(open.error);
    });
    db.close();

    TestBed.createComponent(AppComponent).detectChanges();
    window.dispatchEvent(new Event('online'));

    let names = ['offline-db'];
    for (let i = 0; i < 100 && names.includes('offline-db'); i++) {
      await new Promise(resolve => setTimeout(resolve, 10));
      names = (await indexedDB.databases()).map(d => d.name!);
    }
    expect(names).not.toContain('offline-db');
    TestBed.inject(HttpTestingController).verify();
  });
});

describe('appConfig', () => {
  it('opens each group as a new page', () => {
    TestBed.configureTestingModule({ providers: appConfig.providers });
    expect(TestBed.inject(RouteReuseStrategy)).toBeInstanceOf(PageReuseStrategy);
  });

  for (const method of ['POST', 'PUT', 'DELETE']) {
    it(`an offline ${method} fails like any other request`, async () => {
      TestBed.configureTestingModule({ providers: [...appConfig.providers, provideHttpClientTesting()] });
      spyOnProperty(navigator, 'onLine').and.returnValue(false);
      let outcome = '';
      TestBed.inject(HttpClient).request(method, '/api/x', { body: {} }).subscribe({
        next: () => (outcome = 'next'), error: e => (outcome = `error ${e.status}`), complete: () => (outcome ||= 'silent')
      });
      TestBed.inject(HttpTestingController).match('/api/x').forEach(r => r.error(new ProgressEvent('error')));
      await until(() => outcome !== '');
      expect(outcome).toBe('error 0');
    });
  }
});
