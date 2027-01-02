import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { RouteReuseStrategy, Router, provideRouter } from '@angular/router';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { asyncScheduler } from 'rxjs';
import { environment } from '../environments/environment';
import { AppComponent } from './app.component';
import { appConfig } from './app.config';
import { PageReuseStrategy } from './app.routes';
import { SplitzService } from './splitz/services/splitz.service';
import { sentRequests, until } from './testing/http-testing';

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

  it('has the notice about the new address on every page', () => {
    const fixture = TestBed.createComponent(AppComponent);
    expect(fixture.nativeElement.querySelector('app-new-address-notice')).not.toBeNull();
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

// The whole app with its real pages and interceptors
describe('when the server does not answer', () => {
  const API = environment.apiBaseUrl;
  const DASHBOARD = API + environment.endpoints.DASHBOARD;
  const RECENT = API + environment.endpoints.RECENT + '?limit=50';
  const EXPENSE = API + environment.endpoints.EXPENSE;
  const group = (id: number) => `${API}${environment.endpoints.GROUP}/${id}`;
  const DOWN = { status: 503, statusText: 'Service Unavailable' };
  const members = [{ memberId: 7, memberName: 'Ann', memberEmail: 'ann@example.com' }, { memberId: 8, memberName: 'Bob', memberEmail: 'bob@example.com' }];
  const goa = {
    groupId: 1, name: 'Goa trip', groupBalance: -40, membersCount: 2, members, settlements: [],
    expenses: [{ expenseId: 5, name: 'Fuel', amount: 80, paidBy: 'Bob', payerCount: 1, createdAt: '2026-01-02T10:00:00', youOwe: 40, youLent: 0, category: 8, yourShare: 40 }], canRemoveMembers: true,
    userSummaries: [{ userId: 7, name: 'Ann', balance: -40 }, { userId: 8, name: 'Bob', balance: 40 }],
    debts: [{ fromUserId: 7, fromName: 'Ann', toUserId: 8, toName: 'Bob', amount: 40 }]
  };
  let fixture: ComponentFixture<AppComponent>;
  let http: HttpTestingController;

  const page = () => fixture.nativeElement as HTMLElement;
  const text = () => page().textContent!.replace(/\s+/g, ' ');
  const unavailable = () => text().includes("Splitzy isn't responding");
  const button = (label: string) => [...page().querySelectorAll('button')].filter(b => (b.ariaLabel ?? b.textContent!.trim()) === label).at(-1)!;
  const field = (id: string) => page().querySelector<HTMLInputElement>(`#${id}`)!;
  const type = (id: string, value: string) => {
    field(id).value = value;
    field(id).dispatchEvent(new Event('input'));
  };
  const settled = async () => {
    await new Promise(resolve => setTimeout(resolve, 20));
    fixture.detectChanges();
  };
  const go = async (url: string) => {
    await TestBed.inject(Router).navigateByUrl(url);
    await settled();
  };
  const dashboard = () => http.expectOne(DASHBOARD).flush({
    userId: 7, userName: 'Ann', totalBalance: -40, youOwe: 40, youAreOwed: 0, oweTo: [], owedFrom: [],
    groupWiseSummary: [{ groupId: 1, groupName: 'Goa trip', netBalance: -40 }]
  });
  const openGroup = async () => {
    await go('/group/7/1');
    dashboard();
    http.expectOne(group(1)).flush(goa);
    await settled();
    expect(page().querySelector('main h1')!.textContent).toContain('Goa trip');
  };

  beforeEach(() => {
    localStorage.clear();
    localStorage.setItem('userId', '7');
    localStorage.setItem('token', 'x');
    TestBed.configureTestingModule({ providers: [...appConfig.providers, provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AppComponent);
    fixture.autoDetectChanges();
  });

  afterEach(async () => {
    http.match(() => true);
    fixture.destroy();
    await TestBed.inject(Router).navigateByUrl('/welcome');
    localStorage.clear();
  });

  describe('while saving, the form stays filled in and says why:', () => {
    const alert = () => page().querySelector('dialog [role=alert]')?.textContent?.trim();

    for (const [what, send] of [
      ['a 503', (url: string) => http.expectOne(url).flush('<html>down</html>', DOWN)],
      ['no connection', (url: string) => http.expectOne(url).error(new ProgressEvent('error'))]
    ] as const) {
      it(`the expense form of the frame, ${what}`, async () => {
        await go('/dashboard');
        dashboard();
        button('Add expense').click();
        await until(() => (fixture.detectChanges(), !!field('expense-amount')), 3000);
        http.expectOne(group(1)).flush(goa);
        await settled();
        type('expense-amount', '120');
        type('expense-name', 'Dinner');
        await settled();
        button('Add expense').click();
        button('Add expense').click(); // a double click, before the button is disabled
        send(EXPENSE);
        await settled();
        expect(unavailable()).toBeFalse();
        expect([field('expense-amount').value, field('expense-name').value]).toEqual(['120', 'Dinner']);
        expect(alert()).toBe('Could not add the expense. Please try again.');
        expect(button('Add expense').disabled).toBeFalse();
      });

      it(`settle up, ${what}`, async () => {
        await openGroup();
        button('Settle up').click();
        await until(() => (fixture.detectChanges(), !!field('settle-amount')), 3000);
        type('settle-amount', '12.50');
        await settled();
        button('Record payment').click();
        send(API + environment.endpoints.SETTLEUP);
        await settled();
        expect(unavailable()).toBeFalse();
        expect(field('settle-amount').value).toBe('12.50');
        expect(alert()).toContain("wasn't confirmed");
      });

      it(`the Members dialog, ${what}`, async () => {
        await openGroup();
        button('Group details').click();
        await until(() => (fixture.detectChanges(), !!field('member-email')), 3000);
        http.expectOne(r => r.url.endsWith('/invite-link')).flush({ enabled: false });
        type('member-email', 'cara@example.com');
        await settled();
        field('member-email').form!.requestSubmit();
        send(`${API}${environment.endpoints.ADDUSERTOGROUP}/1`);
        await settled();
        expect(unavailable()).toBeFalse();
        expect(field('member-email').value).toBe('cara@example.com');
        expect(page().querySelector('dialog')!.textContent).toContain('Please try again.');
      });
    }
  });

  describe('while loading, it says so instead of the page:', () => {
    const FAILURES = [
      ['a 503', (url: string) => http.expectOne(url).flush('<html>down</html>', DOWN)],
      ['no connection', (url: string) => http.expectOne(url).error(new ProgressEvent('error'))],
      ['a web page of a proxy', (url: string) => http.expectOne(url).error(new ProgressEvent('error'), { status: 200, statusText: 'OK' })]
    ] as const;
    for (const [what, fail] of FAILURES) {
      it(`the group page, ${what}; "Try again" loads it at the same address`, async () => {
        await go('/group/7/1');
        dashboard();
        fail(group(1));
        await settled();
        expect(unavailable()).toBeTrue();
        expect(page().querySelector('main')).toBeNull();
        expect(page().querySelector('a')!.href).toBe('https://github.com/Splitzzyy/Splitzy/issues');
        button('Try again').click();
        await settled();
        expect(unavailable()).toBeFalse();
        expect(TestBed.inject(Router).url).toBe('/group/7/1');
        dashboard();
        http.expectOne(group(1)).flush(goa);
        await settled();
        expect(page().querySelector('main h1')!.textContent).toContain('Goa trip');
      });
    }

    it('but not after too many requests: the page stays and loads with its own "Try again"', async () => {
      await go('/group/7/1');
      dashboard();
      http.expectOne(group(1)).flush('Slow down', { status: 429, statusText: 'Too Many Requests' });
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector('main [role=alert]')!.textContent).toContain("Couldn't load this group.");
      button('Try again').click();
      await settled();
      http.expectOne(group(1)).flush(goa);
      await settled();
      expect(page().querySelector('main h1')!.textContent).toContain('Goa trip');
    });

    it('the activity page', async () => {
      await go('/recent-activity');
      dashboard();
      http.expectOne(RECENT).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeTrue();
      button('Try again').click();
      await settled();
      http.expectOne(RECENT).flush([]);
      await settled();
      expect(unavailable()).toBeFalse();
      expect(TestBed.inject(Router).url).toBe('/recent-activity');
    });

    it('a request that takes too long', async () => {
      const schedule = spyOn(asyncScheduler, 'schedule').and.callThrough();
      await go('/recent-activity');
      const limits = schedule.calls.all().filter(call => call.args[1] === 10000);
      expect(limits.length).toBe(2); // the sidebar's and the page's
      limits.forEach(({ args }) => args[0].call({ unsubscribe: () => { } } as any));
      await settled();
      expect(unavailable()).toBeTrue();
    });

    it('also when the session could not be renewed', async () => {
      await go('/recent-activity');
      dashboard();
      http.expectOne(RECENT).flush(null, { status: 401, statusText: 'Unauthorized' });
      (await sentRequests(http, API + environment.endpoints.REFRESH))[0].flush({ accessToken: 'new' });
      http.expectOne(RECENT).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeTrue();
      expect(localStorage.getItem('userId')).toBe('7');
    });

    it('and another page is shown as usual', async () => {
      await go('/recent-activity');
      dashboard();
      http.expectOne(RECENT).flush(null, DOWN);
      await settled();
      await go('/dashboard'); // e.g. the browser's Back
      expect(unavailable()).toBeFalse();
      dashboard();
      await settled();
      expect(text()).toContain('Goa trip');
    });
  });

  describe('a page that shows something stays:', () => {
    it('the group page and its open dialog, when loading again fails', async () => {
      await openGroup();
      button('Group details').click();
      await until(() => (fixture.detectChanges(), !!field('member-email')), 3000);
      http.expectOne(r => r.url.endsWith('/invite-link')).flush(null, DOWN);
      type('member-email', 'cara@example.com');
      await settled();
      field('member-email').form!.requestSubmit();
      http.expectOne(`${API}${environment.endpoints.ADDUSERTOGROUP}/1`).flush({ addedUsers: [], invitedEmails: [] });
      http.expectOne(DASHBOARD).flush(null, DOWN);
      await settled();
      http.expectOne(group(1)).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector('main h1')!.textContent).toContain('Goa trip');
      expect(page().querySelector('dialog')!.open).toBeTrue();
    });

    it('the activity page, when loading again fails', async () => {
      await go('/recent-activity');
      dashboard();
      http.expectOne(RECENT).flush([]);
      await settled();
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      http.expectOne(RECENT).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeFalse();
    });

    it('Home, when the activity and the people of a group for the form can\'t be loaded', async () => {
      await go('/dashboard');
      dashboard();
      http.expectOne(r => r.url === API + environment.endpoints.RECENT).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector('main')!.textContent).toContain("Couldn't load activity");
      page().querySelector<HTMLElement>('app-dashboard .btn-main')!.click();
      await until(() => (fixture.detectChanges(), !!page().querySelector('app-expense-modal')), 3000);
      http.expectOne(group(1)).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector('app-expense-modal [role=alert]')).not.toBeNull();
    });

    it('the next page: the one before it cancels its request when it is left', async () => {
      await go('/group/7/1');
      dashboard();
      const late = http.expectOne(group(1));
      await go('/recent-activity');
      http.expectOne(RECENT).flush([]);
      expect(late.cancelled).toBeTrue();
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector('main h1')!.textContent).toContain('Activity');
    });

    it('a form over a page that can\'t load, until the form is closed', async () => {
      await go('/recent-activity');
      dashboard();
      button('New group').click();
      await until(() => (fixture.detectChanges(), !!page().querySelector('app-group-modal input')), 3000);
      const name = page().querySelector<HTMLInputElement>('app-group-modal input')!;
      name.value = 'Flat 302';
      name.dispatchEvent(new Event('input'));
      http.expectOne(RECENT).flush(null, DOWN);
      await settled();
      expect(unavailable()).toBeFalse();
      expect(page().querySelector<HTMLInputElement>('app-group-modal input')!.value).toBe('Flat 302');
      button('Close').click();
      await settled();
      await settled();
      expect(unavailable()).toBeTrue();
    });
  });
});
