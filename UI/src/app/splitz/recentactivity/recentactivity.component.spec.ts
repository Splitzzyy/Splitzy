import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../../../environments/environment';
import { MainLayoutComponent } from '../../layout/main-layout/main-layout.component';
import { FILLS_PAGE } from '../services/api-availability.service';
import { SplitzService } from '../services/splitz.service';
import { until } from '../../testing/http-testing';
import { RecentactivityComponent } from './recentactivity.component';

const url = (endpoint: string) => environment.apiBaseUrl + endpoint;
const RECENT = url(environment.endpoints.RECENT) + '?limit=50';
const expenseUrl = (id: number) => `${url(environment.endpoints.GET_EXPENSE_DETAILS)}/${id}`;
const deleteUrl = (id: number) => `${url(environment.endpoints.DELETE_EXPENSE)}/${id}`;

const NOW = Date.parse('2026-12-23T08:30:00Z'); // Wednesday 23 December 2026, 14:00 in India
const row = (more: object) => ({
  actor: 'Riya', action: 'added', expenseName: 'Dinner', groupName: 'Flat 302', createdAt: '2026-12-23T08:00:00', impact: { type: 'owe', amount: 880.5 },
  groupId: 2, expenseId: null, category: null, yourShare: null, settlementId: null, paidToName: null, ...more
});
const BILL = row({ expenseId: 23, expenseName: 'Electricity bill', category: 3, yourShare: 880.5 });
const PAYMENT = row({ actor: 'Kabir', action: 'settleup', expenseName: 'Paid 1500', settlementId: 5, paidToName: 'You', impact: { type: 'info', amount: 1500 }, createdAt: '2026-12-22T18:20:00' });
const GROCERIES = row({ expenseId: 22, expenseName: 'Groceries', category: 1, yourShare: 1300, createdAt: '2026-12-21T08:00:00' });
const FUEL = row({ expenseId: 21, expenseName: 'Fuel', actor: 'You', impact: { type: 'get_back', amount: 855 }, yourShare: 285, createdAt: '2026-12-12T08:00:00' });
const FEED = [BILL, PAYMENT, GROCERIES, FUEL];
const details = (id: number, name: string, more = {}) => ({ success: true, data: {
  expenseId: id, name, amount: 2641.5, category: 3, paidBy: { userId: 8, userName: 'Riya' }, payments: [{ userId: 8, userName: 'Riya', amount: 2641.5 }],
  splits: [{ userId: 7, userName: 'Ann', amount: 880.5 }, { userId: 8, userName: 'Riya', amount: 1761 }], groupId: 2, groupName: 'Flat 302',
  createdAt: '2026-12-23T08:00:00', addedBy: { userId: 8, userName: 'Riya' }, ...more
} });

@Component({ template: 'Another page' })
class OtherPage { }

describe('RecentactivityComponent', () => {
  let harness: RouterTestingHarness;
  let fixture: ComponentFixture<unknown>;
  let http: HttpTestingController;
  let page: HTMLElement;
  let media: { matches: boolean; change?: () => void };
  let addExpense: jasmine.Spy;

  async function open(address = '/recent-activity', wide = false): Promise<void> {
    localStorage.setItem('userId', '7');
    spyOn(Date, 'now').and.returnValue(NOW);
    media = { matches: wide };
    spyOn(window, 'matchMedia').and.returnValue({
      get matches() { return media.matches; }, addEventListener: (_: string, change: () => void) => media.change = change, removeEventListener: () => { }
    } as unknown as MediaQueryList);
    addExpense = jasmine.createSpy();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: MainLayoutComponent, useValue: { addExpense } },
        provideRouter([{ path: 'recent-activity', component: RecentactivityComponent }, { path: '**', component: OtherPage }])]
    });
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create('/before');
    TestBed.inject(Router).setUpLocationChangeListener(); // follows Back, as in the app
    await harness.navigateByUrl(address);
    fixture = harness.fixture;
    page = fixture.nativeElement;
  }
  const refresh = async () => {
    for (let i = 0; i < 3; i++) {
      await new Promise(resolve => setTimeout(resolve)); // the router follows Back a few moments later
      await fixture.whenStable();
      fixture.detectChanges();
    }
  };
  const feed = async (rows: object[] = FEED) => {
    http.expectOne(RECENT).flush(rows);
    await refresh();
  };
  const answer = async (id: number, name: string, more = {}) => {
    http.expectOne(expenseUrl(id)).flush(details(id, name, more));
    await refresh();
  };
  const text = (element: Element | null | undefined) => element?.textContent!.replace(/\s+/g, ' ').trim() ?? '';
  const button = (label: string) => [...page.querySelectorAll('button')].find(b => (b.ariaLabel ?? text(b)) === label)!;
  const click = async (label: string) => {
    button(label).click();
    await refresh();
  };
  const rowOf = (id: number) => page.querySelector<HTMLButtonElement>(`button[data-expense="${id}"]`)!;
  const paymentRow = (id: number) => page.querySelector<HTMLButtonElement>(`button[data-payment="${id}"]`)!;
  const pick = async (id: number) => {
    rowOf(id).focus();
    rowOf(id).click();
    await refresh();
  };
  const dialog = () => page.querySelector('dialog');
  const panel = () => page.querySelector('app-expense-details > section');
  const address = () => TestBed.inject(Location).path();
  const back = async () => {
    TestBed.inject(Location).back();
    await refresh();
  };
  /** With a space between the parts of a row, as they are read out */
  const rows = () => [...page.querySelectorAll('app-activity-row')].map(line => {
    const [texts, walker] = [[] as string[], document.createTreeWalker(line, NodeFilter.SHOW_TEXT)];
    while (walker.nextNode()) if (walker.currentNode.nodeValue!.trim()) texts.push(walker.currentNode.nodeValue!.trim());
    return texts.join(' ');
  });

  afterEach(() => {
    http.match(({ url }) => url.endsWith('/history')); // of every expense shown, has a spec of its own
    http.verify();
    localStorage.clear();
  });

  describe('list', () => {
    it('groups the rows by day in India, with what each one means for the person', async () => {
      await open();
      await feed();
      expect([...page.querySelectorAll('app-recentactivity section')].map(day => text(day.querySelector('h2')))).toEqual(['Today', 'Yesterday', 'Mon 21 Dec', 'Sat 12 Dec']);
      expect(rows()).toEqual(['Electricity bill Riya paid, Flat 302 Your share −₹880.50', 'Kabir paid you Flat 302 ₹1,500.00',
        'Groceries Riya paid, Flat 302 Your share −₹1,300.00', 'Fuel You paid, Flat 302 You lent +₹855.00']);
      expect(page.querySelectorAll('app-activity-row button').length).withContext('expenses and payments open').toBe(4);
      const color = (amount: string) => [...page.querySelectorAll('app-activity-row span.tabular-nums')].find(span => span.textContent!.trim() === amount)!.className.match(/text-(owe|get|mute)/)![1];
      expect(['−₹880.50', '+₹855.00', '₹1,500.00'].map(color)).withContext('your share, lent, a payment').toEqual(['owe', 'get', 'mute']);
    });

    it('shows both names of a renamed group in full, as text', async () => {
      const [before, after] = ['<b>a</b>'.padEnd(100, 'a'), 'b'.repeat(100)];
      await open();
      await feed([row({ action: 'renamed', logType: 'RenameGroup', expenseName: `"${before}" to "${after}"`, groupName: after }), BILL]);
      expect(rows()[0]).toBe(`Riya renamed "${before}" to "${after}" ${after}`);
      page.style.width = '320px';
      const [line] = [...page.querySelectorAll<HTMLElement>('app-activity-row .font-semibold')];
      expect(line.scrollHeight).withContext('cut off').toBeLessThanOrEqual(line.clientHeight);
      page.style.width = '';
    });

    it('shows what an edit changed, and the row of the expense as it was added', async () => {
      const changes = { name: null, amount: { from: 900, to: 1000 }, category: null, payers: false, shares: true, added: [], addedCount: 0, removed: ['<b>Chen</b>'], removedCount: 1 };
      const original = { name: 'Dinner', amount: 900, category: 1, paidBy: 'Riya', yourShare: 300, impact: { type: 'owe', amount: 300 } };
      await open();
      await feed([row({ actor: 'Ben', action: 'updated', expenseId: 23, changes }), row({ expenseId: 23, yourShare: 500, original })]);
      expect(rows()).toEqual(['Ben edited "Dinner" ₹900.00 to ₹1,000.00. Removed <b>Chen</b> Flat 302', 'Dinner Riya paid, Flat 302 Your share −₹300.00']);
    });

    describe('a deleted group', () => {
      const RESTORE = url('/api/Group/4/restore');
      const DELETED = row({ actor: 'You', action: 'deleted', logType: 'DeleteGroup', logId: 9, expenseName: 'Goa trip', groupName: 'Goa trip', groupId: null, deletedGroupId: 4,
        restoreUntil: '2027-01-22T08:00:00', impact: { type: 'info', amount: 0 } });
      let show: jasmine.Spy;
      beforeEach(async () => {
        await open();
        show = spyOn(TestBed.inject(SplitzService), 'show');
      });

      it('is restored once, and the list is loaded again', async () => {
        await feed([DELETED, BILL]);
        expect(rows()[0]).toBe('You deleted the group "Goa trip" Can be restored until Fri 22 Jan 2027 Restore');
        button('Restore Goa trip').click();
        button('Restore Goa trip').click();
        await refresh();
        const request = http.expectOne(RESTORE);
        expect([request.request.method, !!request.request.headers.get('Idempotency-Key')]).toEqual(['POST', true]);
        expect(button('Restore Goa trip').disabled).toBeTrue();
        request.flush({ success: true, groupName: 'Goa trip', restored: true });
        await feed([row({ actor: 'You', action: 'restored', logType: 'RestoreGroup', logId: 10, expenseName: 'Goa trip' }), { ...DELETED, groupId: 4, deletedGroupId: null, restoreUntil: null }, BILL]);
        expect(rows().slice(0, 2)).toEqual(['You restored the group "Goa trip"', 'You deleted the group "Goa trip"']);
        expect(show).toHaveBeenCalledOnceWith('Goa trip is back', 'success');
        expect(text(document.activeElement)).withContext('focus stays at the row').toContain('You deleted the group');
      });

      it('says why it is not restored, and can be tried again with the same key', async () => {
        await feed([DELETED]);
        const press = async () => {
          await click('Restore Goa trip');
          return http.expectOne(RESTORE);
        };
        const lost = await press();
        lost.error(new ProgressEvent('error'));
        await refresh();
        const again = await press();
        expect(again.request.headers.get('Idempotency-Key')).toBe(lost.request.headers.get('Idempotency-Key'));
        const message = "This group can't be restored any more.";
        again.flush({ code: 'GROUP_NOT_FOUND', message }, { status: 404, statusText: 'Not Found' });
        await feed([BILL]);
        expect(show.calls.mostRecent().args).toEqual([message, 'error']);
        expect(button('Restore Goa trip')).withContext('loaded again, without the group').toBeUndefined();
      });

      it('loses the button when someone else became the creator', async () => {
        await feed([DELETED]);
        await click('Restore Goa trip');
        http.expectOne(RESTORE).flush({ code: 'NOT_ALLOWED', message: 'No' }, { status: 403, statusText: 'Forbidden' });
        await feed([{ ...DELETED, restoreUntil: null }]);
        expect(rows()).toEqual(['You deleted the group "Goa trip"']);
        expect(text(document.activeElement)).withContext('focus stays at the row').toContain('You deleted the group');
      });

      it('has no button for someone who may not restore it', async () => {
        await feed([{ ...DELETED, actor: 'Riya', restoreUntil: null }]);
        expect(rows()).toEqual(['Riya deleted the group "Goa trip"']);
        expect(button('Restore Goa trip')).toBeUndefined();
      });
    });

    it('filters expenses and payments', async () => {
      await open();
      await feed([row({ actor: 'Bob', action: 'joined', expenseName: 'via link', groupName: 'Goa trip' }), ...FEED]);
      expect(rows()).toContain('Bob joined Goa trip via link');
      await click('Payments');
      expect(button('Payments').getAttribute('aria-pressed')).toBe('true');
      expect(rows()).toEqual(['Kabir paid you Flat 302 ₹1,500.00']);
      await click('Expenses');
      expect(rows().map(name => name.split(' ')[0])).toEqual(['Electricity', 'Groceries', 'Fuel']);
      await click('All');
      expect(rows().length).toBe(5);
    });

    it('draws all 50 rows, also after choosing a filter', async () => {
      await open();
      await feed(Array.from({ length: 50 }, (_, i) => i % 5 ? { ...GROCERIES, expenseId: 100 + i } : { ...PAYMENT, settlementId: i }));
      const all = async (count: number) => until(() => (fixture.detectChanges(), rows().length === count));
      await all(50);
      await click('Payments');
      await all(10);
      await click('All');
      await all(50);
    });

    it('draws in one chain, also when filters are chosen quickly, and stops when the page is left', async () => {
      await open();
      http.expectOne(RECENT).flush(Array.from({ length: 50 }, (_, i) => ({ ...BILL, expenseId: i + 1 })));
      const activity = harness.routeDebugElement!.componentInstance as RecentactivityComponent;
      const waiting = new Set<unknown>();
      const [set, clear] = [window.setTimeout, window.clearTimeout];
      spyOn(window, 'setTimeout').and.callFake(((run: () => void, ms?: number) => { const id = set(run, ms); if (!ms) waiting.add(id); return id; }) as any);
      spyOn(window, 'clearTimeout').and.callFake((id: any) => { waiting.delete(id); clear(id); });
      for (const filter of [...activity.filters, ...activity.filters].filter(filter => filter.kind !== 'payment')) activity.choose(filter);
      expect(waiting.size).toBe(1);
      fixture.destroy();
      expect(waiting.size).toBe(0);
    });

    it('says when a filter has nothing', async () => {
      await open();
      await feed([BILL]);
      await click('Payments');
      expect(text(page)).toContain('No payments yet');
      await click('All');
      expect(rows().length).toBe(1);
    });

    it('shows an unknown action as text, and nothing an older API leaves out', async () => {
      await open();
      const old = ({ category, yourShare, settlementId, paidToName, ...rest }: any) => rest;
      await feed([row({ action: 'renamegroup', expenseName: 'Goa 2027' }), ...FEED].map(old));
      expect(rows()).toEqual(['Riya renamegroup Goa 2027 Flat 302', 'Electricity bill Riya paid, Flat 302 You borrowed −₹880.50', 'Kabir paid Flat 302 ₹1,500.00',
        'Groceries Riya paid, Flat 302 You borrowed −₹880.50', 'Fuel You paid, Flat 302 You lent +₹855.00']);
      expect(text(page)).not.toMatch(/undefined|null|NaN/);
    });

    it('starts with an expense when nothing happened yet', async () => {
      await open('/recent-activity', true);
      await feed([]);
      expect(text(page)).toContain('Nothing here yet');
      await click('Add an expense');
      expect(addExpense).toHaveBeenCalledTimes(1);
    });

    it('can try again, and keeps the rows when a later request fails', async () => {
      await open();
      expect(text(page)).toContain('Loading activity');
      const fillsPage = () => http.expectOne(request => request.urlWithParams === RECENT && request.context.get(FILLS_PAGE));
      fillsPage().flush('', { status: 400, statusText: 'Bad' });
      await refresh();
      expect(text(page.querySelector('[role=alert]'))).toBe("Couldn't load activity");
      await click('Try again');
      expect(page.querySelector('[role=alert]')).toBeNull();
      fillsPage().flush(FEED);
      await refresh();
      expect(rows().length).toBe(4);

      TestBed.inject(SplitzService).onDeleteGroup(9).subscribe();
      http.expectOne(request => request.method === 'DELETE').flush({});
      http.expectOne(request => request.urlWithParams === RECENT && !request.context.get(FILLS_PAGE)).error(new ProgressEvent('error'));
      await refresh();
      expect(text(page.querySelector('[role=alert]'))).toBe("Couldn't load activity");
      expect(rows().length).toBe(4);
    });

    it('does nothing with an answer after signing out', async () => {
      await open();
      const request = http.expectOne(RECENT);
      TestBed.inject(SplitzService).setUserId(8);
      expect(request.cancelled).toBeTrue();
    });
  });

  describe('older entries', () => {
    /** A full page of expenses with ids going down from `first`, and the cursor on its last row */
    const batch = (first: number, next: string | null = null, count = 50) =>
      Array.from({ length: count }, (_, i) => ({ ...GROCERIES, expenseId: first - i, expenseName: `Expense ${first - i}`, next: i === count - 1 ? next : null }));
    const older = (cursor: string) => http.expectOne(`${RECENT}&before=${cursor}`);
    const send = async (request: TestRequest, answer: object[]) => {
      request.flush(answer);
      await refresh();
    };
    const ids = () => [...page.querySelectorAll<HTMLElement>('button[data-expense]')].map(line => Number(line.dataset['expense']));
    const drawn = (count: number) => until(() => (fixture.detectChanges(), rows().length === count && (!button('Loading'))), 3000);
    const range = (first: number, count: number) => Array.from({ length: count }, (_, i) => first - i);
    const change = () => {
      TestBed.inject(SplitzService).onDeleteGroup(9).subscribe();
      http.expectOne(request => request.method === 'DELETE').flush({});
    };
    /** Pages of 50 from 1000 down: "a" leads to the second one, "b" to the third */
    const openPages = async (count: number, address?: string) => {
      await open(address);
      await feed(batch(1000, 'c1'));
      for (let i = 1; i < count; i++) {
        await drawn(50 * i);
        await click('Show older');
        await send(older(`c${i}`), batch(1000 - 50 * i, `c${i + 1}`));
      }
      await drawn(50 * count);
    };
    const problem = () => text(page.querySelector('[role=alert]'));

    it('come after the ones that are there, with the focus on the first new one, until there are no more', async () => {
      await openPages(1);
      button('Show older').focus();
      await click('Show older');
      expect(text(document.activeElement)).withContext('it keeps the focus').toBe('Loading');
      await click('Loading'); // nothing: older() below expects one request
      await send(older('c1'), batch(950, null, 20));
      expect(text(document.activeElement)).toContain('Expense 950');
      await drawn(70);
      expect(ids()).toEqual(range(1000, 70));
      expect(text(document.activeElement)).toContain('Expense 950');
      expect(button('Show older')).toBeUndefined();
    });

    it('are not offered by an older API', async () => {
      await open();
      await feed(batch(1000).map(({ next, ...rest }) => rest));
      await drawn(50);
      expect(button('Show older')).toBeUndefined();
    });

    for (const [what, fail] of [
      ['no connection', request => request.error(new ProgressEvent('error'))],
      ['too many requests', request => request.flush('', { status: 429, statusText: 'Too Many Requests' })],
      ['an older API that sends the newest ones again', request => request.flush(batch(1001).map(({ next, ...rest }) => rest))]
    ] as [string, (request: TestRequest) => void][]) {
      it(`${what}: keeps the list and can try again`, async () => {
        await openPages(1);
        button('Show older').focus();
        await click('Show older');
        fail(older('c1'));
        await refresh();
        expect(problem()).toBe("Couldn't load older entries. Please try again.");
        expect(ids()).toEqual(range(1000, 50));
        expect(text(document.activeElement)).toBe('Show older');
        await click('Show older');
        expect(problem()).toBe('');
        await send(older('c1'), batch(950));
        await drawn(100);
        expect(ids()).toEqual(range(1000, 100));
      });
    }

    it('stay after a change: all pages are loaded one after the other, and shown together', async () => {
      await openPages(2);
      change();
      await send(http.expectOne(RECENT), batch(1001, 'd1'));
      expect(ids()).withContext('not before all are there').toEqual(range(1000, 100));
      await send(older('d1'), batch(951, 'd2'));
      expect(ids()).toEqual(range(1001, 100));
      await click('Show older');
      await send(older('d2'), batch(901));
      await drawn(150);
      expect(ids()).toEqual(range(1001, 150));
    });

    it('stay as they were when loading them again fails half way, also because of an older API', async () => {
      await openPages(2);
      for (const fail of [(request: TestRequest) => request.flush('', { status: 429, statusText: 'Too Many Requests' }), (request: TestRequest) => request.flush(batch(1001))]) {
        change();
        await send(http.expectOne(RECENT), batch(1001, 'd1'));
        fail(older('d1'));
        await refresh();
        expect(problem()).toBe("Couldn't load activity");
        expect(ids()).toEqual(range(1000, 100));
      }
      await click('Try again');
      await send(http.expectOne(RECENT), batch(1001, 'd1'));
      await send(older('d1'), batch(951));
      expect(ids()).toEqual(range(1001, 100));
    });

    it('asked for while the list is loaded again: starts again with one page more', async () => {
      await openPages(1);
      change();
      const first = http.expectOne(RECENT);
      await click('Show older');
      expect(first.cancelled).toBeTrue();
      await send(http.expectOne(RECENT), batch(1001, 'd1'));
      await send(older('d1'), batch(951, 'd2'));
      expect(text(document.activeElement)).withContext('the one after the last that was there, 951').toContain('Expense 950');
      await drawn(100);
      expect(ids()).toEqual(range(1001, 100));
    });

    it('something changes while they are on their way: the old answer is dropped, and they come too', async () => {
      await openPages(1);
      await click('Show older');
      const late = older('c1');
      change();
      expect(late.cancelled).toBeTrue();
      await send(http.expectOne(RECENT), batch(1001, 'd1'));
      await send(older('d1'), batch(951));
      await drawn(100);
      expect(ids()).toEqual(range(1001, 100));
    });

    it('are loaded again up to 4 pages; the rest can be asked for, and an open expense stays open', async () => {
      await openPages(5, '/recent-activity?expense=755');
      await answer(755, 'Expense 755');
      change();
      await send(http.expectOne(RECENT), batch(1000, 'd1'));
      await answer(755, 'Expense 755');
      for (let i = 1; i < 4; i++) await send(older(`d${i}`), batch(1000 - 50 * i, `d${i + 1}`));
      await drawn(200);
      expect(ids()).toEqual(range(1000, 200));
      expect(text(dialog())).toContain('Expense 755');
      await click('Show older');
      await send(older('d4'), batch(800));
      await drawn(250);
      expect(ids()).toEqual(range(1000, 250));
    });

    it('an expense and the log of a deleted one with the same id and time are two entries', async () => {
      await open();
      await feed([{ ...GROCERIES, expenseId: 42, next: 'c1' }]);
      await click('Show older');
      await send(older('c1'), [{ ...GROCERIES, expenseId: null, logId: 42, expenseName: 'Fuel', impact: { type: 'info', amount: 855 } }]);
      expect(problem()).toBe('');
      expect(rows().length).toBe(2);
      expect(rows()[0]).toContain('Groceries');
      expect(rows()[1]).toContain('Riya added "Fuel"');
    });

    it('a filter without a row says how far it looked, and keeps the button', async () => {
      await openPages(1);
      await click('Payments');
      expect(text(page)).toContain('No payments in the latest 50 entries');
      button('Show older').focus();
      await click('Show older');
      await send(older('c1'), batch(950, 'c2'));
      expect(text(page)).toContain('No payments in the latest 100 entries');
      expect(text(document.activeElement)).toBe('Show older');
      await click('Show older');
      await send(older('c2'), [...batch(900, null, 3), { ...PAYMENT, next: null }]);
      expect(text(document.activeElement)).toContain('Kabir paid you');
      expect(text(page)).not.toContain('No payments');
      await click('Expenses');
      await drawn(103);
    });

    it('none of the filter among the last ones: says that there are none, and the focus is not lost', async () => {
      await openPages(1);
      await click('Payments');
      button('Show older').focus();
      await click('Show older');
      await send(older('c1'), batch(950));
      expect(text(page)).toContain('No payments yet');
      expect(button('Show older')).toBeUndefined();
      expect(document.activeElement).toBe(page.querySelector('h1'));
    });

    it('have one heading for a day, also when the day has changed in between', async () => {
      await openPages(1);
      (Date.now as jasmine.Spy).and.returnValue(NOW + 24 * 60 * 60 * 1000);
      await click('Show older');
      await send(older('c1'), [{ ...BILL, expenseId: 2, createdAt: GROCERIES.createdAt }]);
      await drawn(51);
      expect(page.querySelectorAll('app-recentactivity section h2').length).toBe(1);
    });
  });

  describe('below 1280px', () => {
    it('opens the expense of the row in a dialog, and Back closes it', async () => {
      await open();
      await feed();
      expect(dialog()).toBeNull();
      await pick(22);
      expect(address()).toBe('/recent-activity?expense=22');
      await answer(22, 'Groceries');
      expect(text(dialog())).toContain('Groceries');
      await back();
      expect(address()).toBe('/recent-activity');
      expect(dialog()).toBeNull();
      expect(document.activeElement).toBe(rowOf(22));
    });

    it('goes back in the history when the dialog is closed, and gives the focus to the row', async () => {
      await open();
      await feed();
      await pick(22);
      button('Close').click();
      await until(() => (fixture.detectChanges(), !dialog()));
      await refresh();
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).toBe(rowOf(22));
      http.expectOne(expenseUrl(22));
      await back();
      expect(address()).withContext('no step left over').toBe('/before');
    });

    it('opens an expense from the address, also one that is not in the list', async () => {
      await open('/recent-activity?expense=99');
      await answer(99, 'Old rent');
      expect(text(dialog())).toContain('Old rent');
      await feed();
      button('Close').click();
      await until(() => (fixture.detectChanges(), !dialog()));
      await refresh();
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).toBe(page.querySelector('h1'));
      await back();
      expect(address()).withContext('replaced, there was no list before').toBe('/before');
    });

    it('explains an address without access', async () => {
      await open('/recent-activity?expense=99');
      http.expectOne(expenseUrl(99)).flush(null, { status: 403, statusText: 'Forbidden' });
      await feed();
      expect(text(dialog())).toContain("This expense was deleted, or you're not in its group.");
    });

    it('closes after a delete, without the row, and goes to the next one', async () => {
      await open();
      await feed();
      await pick(23);
      await answer(23, 'Electricity bill');
      await click('Delete');
      await click('Delete expense');
      http.expectOne(deleteUrl(23)).flush({});
      await until(() => (fixture.detectChanges(), !dialog()));
      await refresh();
      expect(rowOf(23)).toBeNull();
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).withContext('the payment after it').toBe(paymentRow(5));
      await feed([GROCERIES]);
      expect(rows().length).toBe(1);
    });

    it('opens a payment in a dialog, also from the address, and Back closes it', async () => {
      await open('/recent-activity');
      await feed();
      paymentRow(5).click();
      await refresh();
      expect(address()).toBe('/recent-activity?payment=5');
      expect(text(dialog())).toContain('Kabir paid you');
      await back();
      expect(address()).toBe('/recent-activity');
      expect(dialog()).toBeNull();
    });

    it('opens nothing for a payment that is not in the list', async () => {
      await open('/recent-activity?payment=99');
      expect(dialog()).toBeNull();
      await feed();
      expect(dialog()).toBeNull();
      expect(rows().length).toBe(4);
    });

    it('loads the list again after an undo, without the payment', async () => {
      await open('/recent-activity?payment=5');
      await feed();
      await click('Undo');
      await click('Undo payment');
      http.expectOne(request => request.method === 'DELETE' && request.url.endsWith('/api/Settleup/5')).flush({});
      await until(() => (fixture.detectChanges(), !dialog()));
      await refresh();
      expect(address()).toBe('/recent-activity');
      expect(paymentRow(5)).toBeNull();
      expect(document.activeElement).withContext('the one after it').toBe(rowOf(22));
      await feed([row({ actor: 'You', action: 'removed', logType: 'UndoSettleUp', expenseName: 'a payment of ₹1,500.00', logId: 9 }), BILL]);
      expect(rows()[0]).toBe('You removed a payment of ₹1,500.00 Flat 302');
    });
  });

  describe('from 1280px', () => {
    it('starts with a payment when it is the first, and shows the next one once it is undone', async () => {
      await open('/recent-activity', true);
      await feed([PAYMENT, BILL]);
      const payment = () => page.querySelector('app-payment-details > section');
      expect(text(payment())).toContain('Kabir paid you');
      expect(paymentRow(5).getAttribute('aria-current')).toBe('true');
      await click('Undo');
      await click('Undo payment');
      http.expectOne(request => request.method === 'DELETE').flush({});
      await refresh();
      expect(payment()).toBeNull();
      await feed([BILL]);
      await answer(23, 'Electricity bill');
      expect(text(panel())).toContain('Electricity bill');
    });

    it('starts with the first one in the panel, without a step in the history', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      expect(text(panel())).toContain('Electricity bill');
      expect(dialog()).toBeNull();
      expect(rowOf(23).getAttribute('aria-current')).toBe('true');
      expect(address()).toBe('/recent-activity');
      await back();
      expect(address()).toBe('/before');
    });

    it('shows the row clicked last, when the answers come in another order', async () => {
      await open('/recent-activity', true);
      await feed();
      const requests = [http.expectOne(expenseUrl(23))];
      for (const id of [22, 21, 23]) {
        await pick(id);
        if (id !== 23) requests.push(http.expectOne(expenseUrl(id)));
      }
      const last = http.expectOne(expenseUrl(23));
      expect(requests.map(request => request.cancelled)).toEqual([true, true, true]);
      last.flush(details(23, 'Electricity bill'));
      await refresh();
      expect(text(panel())).toContain('Electricity bill');
      await back();
      expect(address()).withContext('one step for all of them').toBe('/recent-activity');
      await back();
      expect(address()).toBe('/before');
    });

    it('shows the last of three clicks made at once', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      [22, 23, 21].forEach(id => rowOf(id).click());
      await refresh();
      http.match(expenseUrl(22)).forEach(request => expect(request.cancelled).toBeTrue());
      await answer(21, 'Fuel');
      expect(address()).toBe('/recent-activity?expense=21');
      expect(text(panel())).toContain('Fuel');
    });

    it('asks once for each expense until something changes', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      await pick(22);
      await answer(22, 'Groceries');
      await pick(23);
      expect(text(panel())).toContain('Electricity bill');
      http.expectNone(expenseUrl(23));

      TestBed.inject(SplitzService).onDeleteGroup(9).subscribe();
      http.expectOne(request => request.method === 'DELETE').flush({});
      await feed();
      await answer(23, 'Electricity bill, corrected');
      expect(text(panel())).toContain('corrected');
    });

    it('moves the focus into the panel, and back to the row when it is closed', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      expect(document.activeElement).withContext('opened by itself').toBe(document.body);
      await pick(22);
      await answer(22, 'Groceries');
      expect(text(document.activeElement)).toBe('Expense');
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      await refresh();
      expect(panel()).toBeNull();
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).toBe(rowOf(22));
      await pick(22);
      expect(text(panel())).toContain('Groceries');
    });

    it('closes the first one too, once', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      const close = button('Close');
      close.click();
      await refresh();
      expect(panel()).toBeNull();
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).toBe(rowOf(23));
    });

    it('shows the next expense after a delete, and keeps it when the new list comes', async () => {
      await open('/recent-activity?expense=22', true);
      await answer(22, 'Groceries');
      await feed();
      await click('Delete');
      await click('Delete expense');
      http.expectOne(deleteUrl(22)).flush({});
      await refresh();
      expect(rowOf(22)).toBeNull();
      expect(address()).toBe('/recent-activity?expense=21');
      expect(document.activeElement).toBe(rowOf(21));
      await answer(21, 'Fuel');
      await feed([row({ action: 'deleted', actor: 'You', expenseName: 'Groceries', deletedExpenseId: 22 }), BILL, PAYMENT, FUEL]);
      expect(text(panel())).toContain('Fuel');
      expect(rows()[0]).toContain('You deleted "Groceries"');
    });

    it('opens a deleted expense only when it is chosen', async () => {
      const gone = row({ action: 'deleted', expenseName: 'Groceries', deletedExpenseId: 22, logId: 1 });
      await open('/recent-activity', true);
      await feed([gone, BILL]);
      await answer(23, 'Electricity bill');
      await click('Delete');
      await click('Delete expense');
      http.expectOne(deleteUrl(23)).flush({});
      await refresh();
      await feed([row({ action: 'deleted', expenseName: 'Electricity bill', deletedExpenseId: 23, logId: 2 }), gone]);
      expect(panel()).toBeNull();

      await pick(22);
      const deleted = () => http.expectOne(expenseUrl(22) + '/deleted').flush(details(22, 'Groceries', { deletedAt: '2026-12-23T08:00:00', deletedBy: { userId: 8, userName: 'Riya' } }));
      deleted(); // without asking for the live one first
      await refresh();
      expect(address()).toBe('/recent-activity?expense=22');
      expect(text(panel())).toContain('Deleted by Riya, Today');

      TestBed.inject(SplitzService).onDeleteGroup(9).subscribe(); // something else changes
      http.expectOne(({ method }) => method === 'DELETE').flush({});
      http.expectOne(RECENT);
      deleted();
      await refresh();
      await click('Restore expense');
      http.expectOne(expenseUrl(22) + '/restore').flush({ restored: true });
      await answer(22, 'Groceries'); // it is known to be back, whatever the row says
      expect(text(panel())).not.toContain('Deleted by');
      http.expectOne(RECENT);
    });

    it('keeps the rows of older deletions when a restored expense is deleted again', async () => {
      const again = { expenseName: 'Groceries', expenseId: 22 };
      await open('/recent-activity', true);
      await feed([row({ ...again, action: 'restored', logId: 3 }), row({ ...again, action: 'deleted', logId: 2 }), row({ ...again, logId: 1 }), FUEL]);
      await answer(22, 'Groceries');
      await click('Delete');
      await click('Delete expense');
      http.expectOne(deleteUrl(22)).flush({});
      await refresh();
      expect(rows().map(shown => /deleted|restored|Fuel/.exec(shown)?.[0])).toEqual(['deleted', 'Fuel']);
      expect(address()).toBe('/recent-activity');
      expect(document.activeElement).withContext('the next one is not the deleted one').toBe(rowOf(21));
      await answer(21, 'Fuel');
      http.expectOne(RECENT);
    });

    it('shows the one before after deleting the last, and nothing after the only one', async () => {
      await open('/recent-activity', true);
      await feed([BILL, FUEL]);
      await answer(23, 'Electricity bill');
      await pick(21);
      await answer(21, 'Fuel');
      for (const id of [21, 23]) {
        await click('Delete');
        await click('Delete expense');
        http.expectOne(deleteUrl(id)).flush({});
        await refresh();
        http.expectOne(RECENT);
        if (id === 21) await answer(23, 'Electricity bill');
      }
      expect(panel()).toBeNull();
      expect(text(page)).toContain('Nothing here yet');
      expect(document.activeElement).toBe(page.querySelector('h1'));
    });

    it('removes nothing when the API refuses to delete', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      await click('Delete');
      await click('Delete expense');
      http.expectOne(deleteUrl(23)).flush('Riya left the group', { status: 400, statusText: 'Bad' });
      await refresh();
      expect(text(panel())).toContain('Riya left the group');
      expect(rows().length).toBe(4);
    });

    it('turns into a dialog when the window gets smaller, only for an expense that was opened', async () => {
      await open('/recent-activity', true);
      await feed();
      await answer(23, 'Electricity bill');
      const resize = async (wide: boolean) => {
        media.matches = wide;
        media.change!();
        await refresh();
      };
      await resize(false);
      expect(page.querySelector('app-expense-details')).toBeNull();
      await resize(true);
      await pick(22);
      await answer(22, 'Groceries');
      await resize(false);
      expect(panel()).toBeNull();
      expect(text(dialog())).toContain('Groceries');
    });
  });
});
