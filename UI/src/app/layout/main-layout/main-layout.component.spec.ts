import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { RouteReuseStrategy, Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../../../environments/environment';
import { PageReuseStrategy, routes } from '../../app.routes';
import { authInterceptor } from '../../interceptors/auth.interceptor';
import { ExpenseModalComponent } from '../../splitz/dashboard/expense-modal/expense-modal.component';
import { GroupModalComponent } from '../../splitz/dashboard/group-modal/group-modal.component';
import { ApiAvailabilityService } from '../../splitz/services/api-availability.service';
import { SplitzService } from '../../splitz/services/splitz.service';
import { TokenRefreshService } from '../../splitz/services/token-refresh.service';
import { until } from '../../testing/http-testing';
import { renderAtWidth } from '../../testing/render-at-width';
import { expectSavedOnce } from '../../testing/save-once';

const { DASHBOARD, RECENT, EXPENSE, CREATE_GROUP, LOGOUT, GROUP } = Object.fromEntries(
  Object.entries(environment.endpoints).map(([name, path]) => [name, environment.apiBaseUrl + path])) as typeof environment.endpoints;
const GOA = { groupId: 1, groupName: 'Goa trip', netBalance: 5950 };
const FLAT = { groupId: 2, groupName: 'Flat 302', netBalance: -2180.5 };
const LUNCH = { groupId: 3, groupName: 'Office lunches', netBalance: 0 };
const answer = (groupWiseSummary: object[], more: object = {}) =>
  ({ userId: 7, userName: 'Ann Lee', totalBalance: 1, youOwe: 0, youAreOwed: 0, oweTo: [], owedFrom: [], groupWiseSummary, ...more });

// The frame around the pages, with the real routes
describe('MainLayoutComponent', () => {
  let harness: RouterTestingHarness;
  let fixture: ComponentFixture<unknown>;
  let http: HttpTestingController;
  let page: HTMLElement;

  async function open(url: string, session: Record<string, string> = { userId: '7', userName: 'Ann Lee', token: 'x' }): Promise<void> {
    localStorage.clear();
    Object.entries(session).forEach(([key, value]) => localStorage.setItem(key, value));
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(), provideRouter(routes),
        { provide: RouteReuseStrategy, useClass: PageReuseStrategy }]
    });
    spyOn(TestBed.inject(TokenRefreshService), 'startAutoRefresh');
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create(url);
    fixture = harness.fixture;
    page = fixture.nativeElement;
    fixture.detectChanges();
  }
  /** Answers the one dashboard request that is running. */
  const dashboard = (groups: object[] = [GOA, FLAT, LUNCH], more = {}) => {
    http.expectOne(DASHBOARD).flush(answer(groups, more));
    fixture.detectChanges();
  };
  const text = (element: Element | null) => element?.textContent!.replace(/\s+/g, ' ').trim();
  const sidebar = () => page.querySelector('.sidebar')!;
  const bar = () => page.querySelector('.mobile-bottom-nav');
  const groupLinks = () => [...sidebar().querySelectorAll('a[href^="/group/"]')];
  const current = (nav: Element | null) => [...nav?.querySelectorAll('[aria-current=page]') ?? []].map(text);
  const button = (label: string, root: Element = page) =>
    [...root.querySelectorAll('button')].find(b => (b.ariaLabel ?? text(b)) === label)!;
  const click = async (element: HTMLElement) => {
    element.click();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const component = <T>(type: new (...args: any[]) => T): T | undefined => fixture.debugElement.query(By.directive(type))?.componentInstance;
  const form = async <T>(type: new (...args: any[]) => T) => {
    await until(() => (fixture.detectChanges(), !!component(type)), 3000);
    return component(type)!;
  };

  afterEach(() => localStorage.clear());

  describe('active item', () => {
    for (const [url, inSidebar, inBar] of [
      ['/dashboard', ['Home'], ['Home']], ['/all-groups', ['Groups'], ['Groups']], ['/recent-activity', ['Activity'], ['Activity']],
      ['/profile', ['AAnn Lee'], ['Account']], ['/group/7/2', ['Flat 302 −₹2,180.50'], null], ['/group/99/2?from=mail#top', ['Flat 302 −₹2,180.50'], null]
    ] as const) {
      it(url, async () => {
        await open(url);
        dashboard();
        expect(current(sidebar())).toEqual([...inSidebar]);
        if (inBar) expect(current(bar())).toEqual([...inBar]);
        else expect(bar()).withContext('the group page has its own actions at the bottom').toBeNull();
      });
    }

    it('follows the navigation', async () => {
      await open('/dashboard');
      dashboard();
      await click(bar()!.querySelector<HTMLElement>('a[href="/recent-activity"]')!);
      expect(current(sidebar())).toEqual(['Activity']);
      expect(current(bar())).toEqual(['Activity']);
    });
  });

  describe('dashboard data', () => {
    for (const url of ['/dashboard', '/all-groups', '/recent-activity', '/profile', '/group/7/1']) {
      it(`takes one request for the frame and ${url}`, async () => {
        await open(url);
        dashboard();
        await fixture.whenStable();
        http.expectNone(DASHBOARD);
        expect(groupLinks().map(text)).toEqual(['Goa trip +₹5,950.00', 'Flat 302 −₹2,180.50', 'Office lunches Settled']);
      });
    }

    it('marks each group with a dot in its color', async () => {
      await open('/dashboard');
      dashboard();
      expect(groupLinks().map(link => link.querySelector('i')!.className.match(/text-\S+/)![0])).toEqual(['text-travel', 'text-housing', 'text-food']);
    });

    it('is loaded again when Home is opened later, and the old numbers stay meanwhile', async () => {
      await open('/recent-activity');
      dashboard([GOA]);
      await harness.navigateByUrl('/dashboard');
      expect(groupLinks().map(text)).toEqual(['Goa trip +₹5,950.00']);
      dashboard([{ ...GOA, netBalance: 10 }]);
      expect(groupLinks().map(text)).toEqual(['Goa trip +₹10.00']);
      expect(text(page.querySelector('app-dashboard'))).toContain('₹10.00');
    });

    it('an expense added with + updates the sidebar and Home with one request', async () => {
      await open('/dashboard');
      dashboard();
      button('Add expense', bar()!).click();
      (await form(ExpenseModalComponent)).save.emit({ groupId: 1, amount: 50, idempotencyKey: 'k' });
      const sent = http.expectOne(EXPENSE);
      expect(sent.request.headers.get('Idempotency-Key')).toBe('k');
      http.expectNone(DASHBOARD);
      sent.flush({});
      dashboard([{ ...GOA, netBalance: 6000 }], { totalBalance: 6000 });
      expect(component(ExpenseModalComponent)).toBeUndefined();
      expect(groupLinks().map(text)).toEqual(['Goa trip +₹6,000.00']);
      expect(text(page.querySelector('app-dashboard'))).toContain('₹6,000.00');
    });

    it('an answer from before the change does not win over the reload', async () => {
      await open('/dashboard');
      const before = http.expectOne(DASHBOARD);
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      expect(before.cancelled).toBeTrue();
      dashboard([FLAT]);
      expect(groupLinks().map(text)).toEqual(['Flat 302 −₹2,180.50']);
    });

    it('can be tried again when it fails', async () => {
      await open('/recent-activity');
      http.expectOne(DASHBOARD).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(text(sidebar())).toContain('Could not load your groups.');
      await click(button('Try again', sidebar()));
      expect(text(sidebar())).not.toContain('Could not load');
      dashboard([GOA]);
      expect(groupLinks().length).toBe(1);
    });

    for (const url of ['/dashboard', '/all-groups', '/recent-activity', '/profile', '/group/7/1']) {
      it(`failing on the server leaves ${url} open`, async () => {
        await open(url);
        http.expectOne(DASHBOARD).flush({}, { status: 500, statusText: 'Server Error' });
        fixture.detectChanges();
        expect((TestBed.inject(ApiAvailabilityService) as any).apiStatusSubject.value.isAvailable).toBeTrue();
        expect(button('Try again', sidebar())).toBeDefined();
        const own = button('Try again', page.querySelector('main')!);
        expect(!!own).withContext('Home and Groups show nothing without it').toBe(['/dashboard', '/all-groups'].includes(url));
        if (!own) return;
        await click(own);
        dashboard([GOA]);
        expect(text(page.querySelector('main'))).toContain('Goa trip');
      });
    }

    it('says so when the numbers could not be updated after a change', async () => {
      await open('/dashboard');
      dashboard([GOA]);
      const show = spyOn(TestBed.inject(SplitzService), 'show');
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      http.expectOne(r => r.method === 'DELETE').flush({});
      http.expectOne(DASHBOARD).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(show).toHaveBeenCalledOnceWith('Could not update your balances. The numbers here may be old.', 'error', 5000);
      expect(groupLinks().length).toBe(1);
    });

    const logOutAndIn = async () => {
      TestBed.inject(SplitzService).logout();
      http.expectOne(LOGOUT).flush({});
      await fixture.whenStable();
      expect(TestBed.inject(Router).url).toBe('/welcome');
      const service = TestBed.inject(SplitzService);
      service.setUserId(8);
      service.setToken('y');
      await harness.navigateByUrl('/dashboard');
      fixture.detectChanges();
    };
    const bob = () => {
      dashboard([FLAT], { userId: 8, userName: 'Bob' });
      expect(groupLinks().map(link => link.getAttribute('href'))).toEqual(['/group/8/2']);
      expect(text(sidebar())).toContain('Bob');
    };

    it('of the first person is gone after logging out and in as someone else', async () => {
      await open('/dashboard');
      dashboard([GOA]);
      await logOutAndIn();
      expect(groupLinks()).toEqual([]);
      expect(text(page)).not.toContain('Goa trip');
      expect(text(page)).not.toContain('Ann');
      bob();
    });

    it('of the first person is not shown when it arrives after the next one signed in', async () => {
      await open('/dashboard');
      const slow: TestRequest = http.expectOne(DASHBOARD);
      await logOutAndIn();
      expect(slow.cancelled).withContext('nobody waits for it any more').toBeTrue();
      bob();
    });

    it('is not asked for when a change is confirmed after logging out', async () => {
      await open('/dashboard');
      dashboard();
      TestBed.inject(SplitzService).onDeleteExpense(5).subscribe();
      const slow = http.expectOne(r => r.method === 'DELETE');
      TestBed.inject(SplitzService).clearLocalSession();
      slow.flush({});
      http.expectNone(DASHBOARD);
    });
  });

  it('shows the page and finds a new token when only the token is missing', async () => {
    await open('/profile', { userId: '7' });
    expect(page.querySelector('app-profile')).not.toBeNull();
    const sent = http.expectOne(DASHBOARD);
    expect(sent.request.headers.has('Authorization')).toBeFalse();
  });

  it('opens another group from the sidebar as a new page', async () => {
    await open('/group/7/1');
    dashboard();
    http.expectOne(`${GROUP}/1`).flush({ groupId: 1, name: 'Goa trip', members: [], settlements: [], userSummaries: [], expenses: [{ expenseId: 1, name: 'Shack', amount: 1, createdAt: '2026-12-01T10:00:00' }] });
    await click(groupLinks()[1] as HTMLElement);
    expect(TestBed.inject(Router).url).toBe('/group/7/2');
    expect(text(page.querySelector('app-groups'))).not.toContain('Goa trip');
    http.expectOne(`${GROUP}/2`).flush({ groupId: 2, name: 'Flat 302', members: [], settlements: [], userSummaries: [], expenses: [] });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(text(page.querySelector('app-groups h1'))).toBe('Flat 302');
    expect(text(page.querySelector('app-groups'))).not.toContain('Shack');
  });

  describe('+', () => {
    it('opens the expense form with the groups to choose from, and saves to the first one', async () => {
      await open('/recent-activity');
      dashboard([GOA, FLAT]);
      button('Add expense', bar()!).click();
      const modal = await form(ExpenseModalComponent);
      expect(modal.groups.map(g => [g.groupId, g.groupName])).toEqual([[1, 'Goa trip'], [2, 'Flat 302']]);
      expect([modal.currentUserId, modal.addOrEdit, modal.groupId]).toEqual([7, 'Add', 1]);
      http.expectOne(`${GROUP}/1`).flush({ members: [{ memberId: 7, memberName: 'Ann' }, { memberId: 8, memberName: 'Bob' }] });
      modal.amount = 100;
      modal.description = 'Dinner';
      modal.saveExpense();
      const { body } = http.expectOne(EXPENSE).request;
      expect([body.groupId, body.paidByUserId, body.splitDetails]).toEqual([1, 7, [{ userId: 7, amount: 50 }, { userId: 8, amount: 50 }]]);
    });

    it('closes the expense form again', async () => {
      await open('/recent-activity');
      dashboard([GOA]);
      button('Add expense', bar()!).click();
      const modal = await form(ExpenseModalComponent);
      modal.close.emit();
      fixture.detectChanges();
      expect(component(ExpenseModalComponent)).toBeUndefined();
    });

    it('asks for a group first when there is none', async () => {
      await open('/recent-activity');
      dashboard([]);
      button('Add expense', bar()!).click();
      await form(GroupModalComponent);
      expect(component(ExpenseModalComponent)).toBeUndefined();
    });

    it('waits for the groups when they are still loading', async () => {
      await open('/recent-activity');
      await click(button('Add expense', bar()!));
      expect(button('Add expense', bar()!).ariaBusy).toBe('true');
      dashboard([GOA]);
      await form(ExpenseModalComponent);
    });

    it('says so when the groups cannot be loaded', async () => {
      await open('/recent-activity');
      const show = spyOn(TestBed.inject(SplitzService), 'show');
      await click(button('Add expense', bar()!));
      http.expectOne(DASHBOARD).error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(show).toHaveBeenCalledOnceWith('Could not load your groups. Please try again.', 'error');
      dashboard2();
      expect(component(ExpenseModalComponent)).toBeUndefined();
    });
    const dashboard2 = () => {
      button('Try again', sidebar()).click();
      dashboard([GOA]);
    };

    it('keeps the form with what was typed when saving fails, and says why', async () => {
      await open('/dashboard');
      dashboard();
      const show = spyOn(TestBed.inject(SplitzService), 'show');
      button('Add expense', bar()!).click();
      const modal = await form(ExpenseModalComponent);
      modal.description = 'Dinner';
      modal.save.emit({ groupId: 1, idempotencyKey: 'k' });
      fixture.detectChanges();
      expect(modal.saving).toBeTrue();
      http.expectOne(EXPENSE).flush({ message: 'Dev is not in this group' }, { status: 400, statusText: 'Bad Request' });
      fixture.detectChanges();
      expect(page.querySelector('app-expense-modal [role=alert]')!.textContent).toBe('Dev is not in this group');
      expect(show).not.toHaveBeenCalled();
      expect(component(ExpenseModalComponent)).toBe(modal);
      expect([modal.saving, modal.description]).toEqual([false, 'Dinner']);
      http.expectNone(DASHBOARD);
    });

    it('closes the form when the person goes to another page', async () => {
      await open('/dashboard');
      dashboard();
      button('Add expense', bar()!).click();
      await form(ExpenseModalComponent);
      await harness.navigateByUrl('/recent-activity');
      fixture.detectChanges();
      expect(component(ExpenseModalComponent)).toBeUndefined();
    });

    it('shows the new expense on the activity page', async () => {
      await open('/recent-activity');
      dashboard();
      http.expectOne(RECENT + '?limit=50').flush([]);
      button('Add expense', bar()!).click();
      (await form(ExpenseModalComponent)).save.emit({ groupId: 1, idempotencyKey: 'k' });
      http.expectOne(EXPENSE).flush({});
      http.expectOne(RECENT + '?limit=50').flush([{ actor: 'You', action: 'added', expenseName: 'Dinner', groupName: 'Goa trip', createdAt: '2026-12-20T10:00:00', impact: { type: 'info', amount: 0 } }]);
      await fixture.whenStable();
      fixture.detectChanges();
      expect(text(page.querySelector('app-recentactivity'))).toContain('Dinner');
    });
  });

  describe('a new group', () => {
    const type = (value: string) => {
      const name = page.querySelector<HTMLInputElement>('#group-name')!;
      name.value = value;
      name.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    const create = async (name: string) => {
      await form(GroupModalComponent);
      type(name);
      button('Create group').click();
      fixture.detectChanges();
      return http.expectOne(CREATE_GROUP);
    };
    const url = () => TestBed.inject(Router).url;

    it('from the sidebar is saved once, also when the answer is lost', async () => {
      await open('/recent-activity');
      dashboard([]);
      button('New group', sidebar()).click();
      await form(GroupModalComponent);
      type('Trip');
      expectSavedOnce(fixture, http, 'app-group-modal', CREATE_GROUP, 'Create group', () => type('Trip 2'));
    });

    for (const [place, path, opener] of [
      ['the sidebar', '/recent-activity', () => button('New group', sidebar())],
      ['+ without a group', '/recent-activity', () => button('Add expense', bar()!)],
      ['Groups', '/all-groups', () => button('Create a group')],
      ['Home', '/dashboard', () => [...page.querySelectorAll('app-dashboard button')].find(b => /Create.*Group/i.test(b.textContent!)) as HTMLElement]
    ] as const) {
      it(`from ${place} opens, and is in the sidebar, in Groups and on Home without loading the page again`, async () => {
        await open(path);
        dashboard([]);
        opener().click();
        (await create('Ladakh')).flush({ groupId: 9, name: 'Ladakh', members: [] });
        dashboard([{ groupId: 9, groupName: 'Ladakh', netBalance: 0 }]);
        await fixture.whenStable();
        fixture.detectChanges();
        expect(url()).toBe('/group/7/9');
        expect([component(GroupModalComponent), component(ExpenseModalComponent)]).toEqual([undefined, undefined]);
        expect(groupLinks().map(text)).toEqual(['Ladakh Settled']);
        for (const other of ['/all-groups', '/dashboard']) {
          await harness.navigateByUrl(other);
          fixture.detectChanges();
          expect(text(page.querySelector('main'))).withContext(other).toContain('Ladakh');
        }
      });
    }

    it('from + opens the group also when the answer has no id', async () => {
      await open('/recent-activity');
      dashboard([]);
      button('Add expense', bar()!).click();
      (await create('Ladakh')).flush({});
      const [forTheStore, forTheForm] = http.match(DASHBOARD);
      const list = answer([{ groupId: 9, groupName: 'Ladakh', netBalance: 0 }]);
      forTheStore.flush(list);
      fixture.detectChanges();
      expect(component(GroupModalComponent)).withContext('not replaced by the expense form').toBeDefined();
      forTheForm.flush(list);
      await fixture.whenStable();
      expect(url()).toBe('/group/7/9');
    });

    it('stays open while saving when the person goes back', async () => {
      await open('/recent-activity');
      dashboard([]);
      button('New group', sidebar()).click();
      const sent = await create('Ladakh');
      await harness.navigateByUrl('/profile');
      fixture.detectChanges();
      sent.error(new ProgressEvent('error'));
      fixture.detectChanges();
      expect(page.querySelector<HTMLInputElement>('#group-name')?.value).toBe('Ladakh');
      await harness.navigateByUrl('/recent-activity');
      fixture.detectChanges();
      expect(component(GroupModalComponent)).toBeUndefined();
    });
  });

  describe('layout', () => {
    const LONG = 'A very long group name '.repeat(5).slice(0, 100);
    const many = (count: number) => Array.from({ length: count }, (_, i) =>
      ({ groupId: i + 1, groupName: i ? `Group ${i}` : LONG, netBalance: i ? 0 : -9999999.99 }));
    const at = (width: number, check: (doc: Document) => void) => {
      const doc = renderAtWidth(page, width);
      try {
        check(doc);
      } finally {
        doc.defaultView!.frameElement!.remove();
      }
    };
    const box = (element: Element) => element.getBoundingClientRect();
    const visible = (element: Element) => element.getClientRects().length > 0;

    for (const count of [0, 1, 40]) {
      it(`${count} groups at 1024 px: names are cut, amounts never, and the profile stays in view`, async () => {
        await open('/recent-activity');
        const profile = () => {
          let top = 0;
          at(1024, doc => top = box(doc.querySelector('.sidebar a[href="/profile"]')!).top);
          return top;
        };
        const before = profile();
        dashboard(many(count));
        expect(profile()).withContext('nothing moves when the groups arrive').toBe(before);
        at(1024, doc => {
          expect(doc.body.scrollWidth).toBeLessThanOrEqual(1024);
          expect(box(doc.querySelector('.sidebar')!).width).toBe(260);
          expect(box(doc.querySelector('main')!).width).withContext('sidebar and page side by side').toBeLessThanOrEqual(1024);
          expect(box(doc.querySelector('.sidebar a[href="/profile"]')!).bottom).toBeLessThanOrEqual(900);
          const links = [...doc.querySelectorAll('.sidebar a[href^="/group/"]')];
          expect(links.length).toBe(count);
          expect(text(doc.querySelector('.sidebar'))!.includes('None yet.')).toBe(count === 0);
          if (!count) return;
          const [name, amount] = [...links[0].querySelectorAll('span')];
          expect([text(name), text(amount)]).toEqual([LONG.trim(), '−₹99,99,999.99']);
          expect(name.scrollWidth).withContext('cut').toBeGreaterThan(name.clientWidth);
          expect(amount.scrollWidth).withContext('whole').toBeLessThanOrEqual(amount.clientWidth);
          expect(box(amount).right).toBeLessThanOrEqual(box(links[0]).right);
          const list = links[0].closest('ul')!.parentElement!;
          expect(list.scrollHeight > list.clientHeight).withContext('scrolls by itself').toBe(count === 40);
        });
      });
    }

    for (const width of [360, 412, 768, 1023, 1024, 1366, 1920]) {
      it(`one navigation at ${width} px, every target at least 44 px, no sideways scrolling`, async () => {
        await open('/recent-activity');
        dashboard();
        at(width, doc => {
          const navs = [...doc.querySelectorAll('nav')].filter(visible);
          expect(navs.length).toBe(1);
          expect(navs[0].classList).toContain(width < 1024 ? 'mobile-bottom-nav' : 'sidebar');
          expect(doc.body.scrollWidth).toBeLessThanOrEqual(width);
          for (const target of navs[0].querySelectorAll('a, button')) {
            expect(box(target).height).withContext(text(target)!).toBeGreaterThanOrEqual(44);
            expect(box(target).width).withContext(text(target)!).toBeGreaterThanOrEqual(44);
          }
          const main = doc.querySelector('main')!;
          if (width < 1024) expect(parseFloat(getComputedStyle(main).paddingBottom)).withContext('the bar hides nothing').toBeGreaterThanOrEqual(box(navs[0]).height);
        });
      });
    }
  });
});
