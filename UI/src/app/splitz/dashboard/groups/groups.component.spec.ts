import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { RouteReuseStrategy, Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { environment } from '../../../../environments/environment';
import { PageReuseStrategy } from '../../../app.routes';
import { until } from '../../../testing/http-testing';
import { renderAtWidth } from '../../../testing/render-at-width';
import { expectSavedOnce } from '../../../testing/save-once';
import { FILLS_PAGE } from '../../services/api-availability.service';
import { DashboardStore } from '../../services/dashboard.store';
import { SplitzService } from '../../services/splitz.service';
import { ExpenseDetailsComponent } from '../../expense-details/expense-details.component';
import { PaymentDetailsComponent } from '../../payment-details/payment-details.component';
import { ExpenseModalComponent } from '../expense-modal/expense-modal.component';
import { MembersDialogComponent } from '../members-dialog/members-dialog.component';
import { SettleupComponent } from '../settleup/settleup.component';
import { GroupDebt, GroupExpense, GroupOverview } from './group-overview';
import { GroupsComponent } from './groups.component';

@Component({ template: '' })
class OtherPage { }

describe('GroupsComponent', () => {
  const api = (endpoint: string) => `${environment.apiBaseUrl}${endpoint}`;
  const overviewOf = (groupId: number) => api(`${environment.endpoints.GROUP}/${groupId}`);
  const OVERVIEW = overviewOf(1);
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let show: jasmine.Spy;

  const expense = (expenseId: number, more: Partial<GroupExpense> = {}): GroupExpense => ({
    expenseId, name: `Expense ${expenseId}`, amount: 100, paidBy: 'Bob', payerCount: 1, youOwe: 50, youLent: 0, category: 1, yourShare: 50,
    createdAt: new Date(Date.UTC(2026, 0, 31) - expenseId * 864e5).toISOString().slice(0, -1), ...more
  });
  const debt = (fromUserId: number, toUserId: number, amount: number): GroupDebt => ({ fromUserId, fromName: `P${fromUserId}`, toUserId, toName: `P${toUserId}`, amount });
  const group = (more: Partial<GroupOverview> = {}): GroupOverview => ({
    groupId: 1, name: 'Trip', createdAt: '2025-02-03T09:00:00', membersCount: 2, settlements: [], debts: [debt(7, 8, 100)], expenses: [expense(1)],
    members: [{ memberId: 7, memberName: 'Me', memberEmail: 'me@x.in' }, { memberId: 8, memberName: 'Bob <b>', memberEmail: 'bob@x.in' }],
    userSummaries: [{ userId: 7, name: 'Me', balance: -100 }, { userId: 8, name: 'Bob <b>', balance: 100 }], ...more
  });

  const page = () => harness.routeNativeElement!;
  const refresh = () => harness.detectChanges();
  const text = (selector?: string) => {
    refresh();
    return (selector ? page().querySelector(selector)?.textContent : page().textContent)?.trim().replace(/\s+/g, ' ');
  };
  const buttons = (label: string) => ([...page().querySelectorAll('button')] as HTMLButtonElement[])
    .filter(b => (b.ariaLabel ?? b.textContent!.trim().replace(/\s+/g, ' ')) === label);
  const press = (label: string) => { refresh(); buttons(label)[0].click(); refresh(); };
  const dialog = <T>(type: new (...args: any[]) => T) => harness.routeDebugElement!.query(By.directive(type))?.componentInstance as T;
  /** The forms are loaded when they are opened */
  const opened = async <T>(type: new (...args: any[]) => T) => {
    await until(() => (refresh(), !!dialog(type)), 2000);
    return dialog(type);
  };
  const soon = () => new Promise(resolve => setTimeout(resolve, 20));
  /** The one request for the group after a change */
  const reloaded = async (answer = group()) => {
    await soon();
    const request = http.expectOne(OVERVIEW);
    request.flush(answer);
    refresh();
  };
  const open = async (answer: GroupOverview | null = group(), address = '/group/7/1') => {
    await harness.navigateByUrl(address);
    if (answer) http.expectOne(OVERVIEW).flush(answer);
    refresh();
  };

  beforeEach(async () => {
    localStorage.setItem('userId', '7');
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(), { provide: RouteReuseStrategy, useClass: PageReuseStrategy },
        provideRouter([{ path: 'group/:userId/:groupId', component: GroupsComponent }, ...['dashboard', 'recent-activity', 'all-groups'].map(path => ({ path, component: OtherPage }))])
      ]
    });
    http = TestBed.inject(HttpTestingController);
    show = spyOn(TestBed.inject(SplitzService), 'show');
    harness = await RouterTestingHarness.create();
    document.body.append(harness.fixture.nativeElement);
  });
  afterEach(() => {
    http.match(api('/api/Expense/capabilities'));
    http.match(({ url }) => url.endsWith('/history')); // of every expense shown, has a spec of its own
    http.verify();
    localStorage.clear();
  });

  it('shows the balance, the expenses, who pays whom and the spending', async () => {
    await open();
    expect(text('h1')).toBe('Trip');
    expect(text('h1 + p')).toBe('2 members');
    expect(text()).toContain('You owe₹100.00');
    expect(text('ul')).toContain('Expense 1');
    expect(text('app-group-balances')).toContain('You pay P8₹100.00');
    expect(text('app-group-spending')).toContain('Spent since the start₹100.00');
  });

  for (const [balances, label] of [
    [[5950, -5950], "You're owed₹5,950.00"], [[0, 0], 'Everyone is settled₹0.00'], [[0, 5, -5], "You're settled₹0.00"]
  ] as const) {
    it(`says "${label}"`, async () => {
      await open(group({ userSummaries: balances.map((balance, i) => ({ userId: 7 + i, name: 'x', balance })) }));
      expect(text()).toContain(label);
      expect(buttons('Settle up').filter(b => b.closest('.fixed'))).withContext('in the bar only for someone who owes').toEqual([]);
    });
  }

  it('does not fill the page with undefined from an older API', async () => {
    const { category, yourShare, payerCount, ...old } = expense(1);
    const { debts, ...rest } = group({ expenses: [old] });
    await open(rest);
    expect(text()).toContain('You borrowed');
    expect(text()).not.toMatch(/undefined|null|NaN/);
  });

  describe('a new group', () => {
    const fresh = (members: [string, boolean?][]) => group({
      expenses: [], debts: [], userSummaries: [], members: members.map(([memberName, isRegistered], i) => ({ memberId: 7 + i, memberName, memberEmail: '', isRegistered }))
    });

    it('offers the first expense and to invite people', async () => {
      await open(fresh([['Me', true], ['Kabir', false], ['Meera', false]]));
      expect(text('h2')).toBe('Ready for the first expense');
      expect(text('h2 + p')).toBe('Kabir and Meera have been invited by email. You can add expenses before they join.');
      expect(text()).not.toContain('Spending');
      press('Add an expense');
      (await opened(ExpenseModalComponent)).close.emit();
      press('Invite more people');
      await opened(MembersDialogComponent);
    });

    describe('currency', () => {
      const empty = (more: Partial<GroupOverview>) => ({ ...fresh([['Me'], ['Bob']]), ...more });
      const CURRENCY = api('/api/Group/1/currency');
      const dropdown = () => page().querySelector<HTMLSelectElement>('#change-currency')!;
      const change = async (to: string) => {
        press('Change currency');
        await until(() => (refresh(), !!dropdown()), 2000);
        dropdown().value = to;
        dropdown().dispatchEvent(new Event('change'));
        press('Save');
      };
      const allow = () => {
        TestBed.inject(DashboardStore).load();
        http.expectOne(api(environment.endpoints.DASHBOARD)).flush({ userName: 'Me', groupWiseSummary: [], newGroupCurrencies: ['INR', 'USD'], newGroupCurrency: 'INR' });
      };

      it('is not mentioned while there are only rupees', async () => {
        await open(empty({ currency: 'INR', canChangeCurrency: false }));
        expect(text()).not.toContain('Currency');
      });

      it('is shown to everyone, but only some can change it', async () => {
        await open(empty({ currency: 'GBP', canChangeCurrency: false }));
        expect(text()).toContain('CurrencyGBP · British Pound');
        expect(text()).toContain('£0.00');
        expect(buttons('Change currency')).toEqual([]);
      });

      it('can be changed, and the page is loaded again', async () => {
        await open(empty({ currency: 'GBP', canChangeCurrency: true }));
        allow();
        await change('USD');
        const request = http.expectOne(CURRENCY);
        expect([request.request.method, request.request.body]).toEqual(['PUT', { currency: 'USD' }]);
        expect(request.request.headers.get('Idempotency-Key')).toBeTruthy();
        request.flush({});
        http.expectOne(api(environment.endpoints.DASHBOARD));
        expect(show).toHaveBeenCalledOnceWith('Currency changed', 'success');
        await reloaded(empty({ currency: 'USD', canChangeCurrency: true }));
        expect(text()).toContain('CurrencyUSD · US Dollar');
        expect(dropdown()).toBeNull();
      });

      it('says that the others are loading, and offers to try again when that fails', async () => {
        await open(empty({ currency: 'GBP', canChangeCurrency: true }));
        press('Change currency');
        await until(() => (refresh(), !!dropdown()), 2000);
        const offered = () => [...dropdown().options].map(option => option.value);
        const answer = () => http.expectOne(api(environment.endpoints.DASHBOARD));
        expect(offered()).toEqual(['GBP']);
        expect(text('app-change-currency')).toContain('Loading the other currencies');
        answer().flush('', { status: 500, statusText: 'Error' });
        refresh();
        expect(text('app-change-currency')).toContain("The other currencies didn't load.");
        press('Try again');
        answer().flush({ userName: 'Me', groupWiseSummary: [], newGroupCurrencies: ['INR', 'USD'], newGroupCurrency: 'INR' });
        refresh();
        expect(offered()).toEqual(['GBP', 'INR', 'USD']);
        expect(dropdown().value).toBe('GBP');
        expect(text('app-change-currency')).not.toContain('other currencies');
      });

      it('offers the one it has, also when new groups cannot have it', async () => {
        await open(empty({ currency: 'GBP', canChangeCurrency: true }));
        allow();
        await change('GBP');
        expect(dropdown()).withContext('nothing to save').toBeNull();
      });

      it('says why it cannot be changed any more, and loads what was added meanwhile', async () => {
        await open(empty({ currency: 'GBP', canChangeCurrency: true }));
        allow();
        await change('USD');
        const message = 'The currency is fixed after the first expense or payment.';
        http.expectOne(CURRENCY).flush({ code: 'CURRENCY_LOCKED', message }, { status: 409, statusText: 'Conflict' });
        expect(text('app-change-currency [role=alert]')).toBe(message);
        await reloaded(group({ currency: 'GBP' }));
        expect(text('app-change-currency [role=alert]')).withContext('the reason stays').toBe(message);
      });
    });

    for (const [members, expected] of [
      [[['Me'], ['Bob']], 'Add what someone paid, and Splitzy works out who owes whom.'],
      [[['Me', true], ['Bob', false]], 'Bob has been invited by email. You can add expenses before they join.'],
      [[['A', false], ['B', false], ['C', false], ['D', false]], 'A, B and 2 others have been invited by email. You can add expenses before they join.']
    ] as [[string, boolean?][], string][]) {
      it(`says "${expected}"`, async () => {
        await open(fresh(members));
        expect(text('h2 + p')).toBe(expected);
      });
    }
  });

  describe('many expenses', () => {
    const names = () => [...page().querySelectorAll('li[data-row]')].map(row => /Expense \d+/.exec(row.textContent!)![0]);
    const drawn = async (count: number) => {
      await until(() => (refresh(), names().length >= count));
      await soon();
      expect(names().length).toBe(count);
    };
    const list = (count: number) => group({ expenses: Array.from({ length: count }, (_, i) => expense(i + 1)) });

    it('draws 30, then more, and moves the focus to the first new one', async () => {
      await open(list(100));
      expect(names().length).withContext('the first ones at once').toBe(6);
      await drawn(30);
      press('Show earlier expenses');
      expect(document.activeElement!.textContent).toContain('Expense 31');
      await drawn(60);
      expect(document.activeElement!.textContent).toContain('Expense 31');
      press('Show earlier expenses');
      await drawn(100);
      expect(buttons('Show earlier expenses')).toEqual([]);
      expect(text('dl')).withContext('all of them count').toContain('₹10,000.00');
    });

    it('keeps them when the group is loaded again', async () => {
      await open(list(100));
      await drawn(30);
      press('Show earlier expenses');
      await drawn(60);
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await reloaded(list(101));
      expect(names().length).toBe(60);
    });
  });

  describe('loading', () => {
    it('does not move the page when the name arrives', async () => {
      await open(null);
      const heights = () => [360, 1024].map(width => {
        const copy = renderAtWidth(page(), width);
        const height = copy.querySelector('app-groups > div > div')!.getBoundingClientRect().height;
        copy.defaultView!.frameElement!.remove();
        return height;
      });
      const before = heights();
      http.expectOne(OVERVIEW).flush(group());
      refresh();
      expect(heights()).toEqual(before);
    });

    it('the icons on the color of the group have its text color on a phone', async () => {
      await open();
      for (const [width, same] of [[412, true], [1024, false]] as const) {
        const copy = renderAtWidth(page(), width);
        const color = (selector: string) => copy.defaultView!.getComputedStyle(copy.querySelector(selector)!).color;
        expect(color('[aria-label=Back]')).toBe(color('h1'));
        expect(color('[aria-label="Group details"]') === color('h1')).withContext(`${width}px, from 1024px a white button`).toBe(same);
        copy.defaultView!.frameElement!.remove();
      }
    });

    it('asks once, without a limit', async () => {
      await open(null);
      const request = http.expectOne(r => r.url === OVERVIEW);
      expect(request.request.params.keys()).toEqual([]);
      expect(text('[role=status]')).toBe('Loading the group');
      request.flush(group());
      expect(text()).not.toContain('Loading the group');
    });

    // Opening such an address: app.routes.spec.ts
    for (const status of [403, 404]) {
      it(`${status} after a change: only says that the group is not there`, async () => {
        await open();
        TestBed.inject(SplitzService).paymentChanged.next(1);
        await soon();
        http.expectOne(OVERVIEW).flush('no', { status, statusText: 'No' });
        expect(text()).toBe("We can't find that groupIt was deleted, or you're no longer a member.Go to home");
        expect(show).not.toHaveBeenCalled();
      });
    }

    it('may be replaced by "Splitzy isn\'t responding" only while it is empty', async () => {
      await open(null);
      const first = http.expectOne(OVERVIEW);
      expect(first.request.context.get(FILLS_PAGE)).toBeTrue();
      first.flush(group());
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await soon();
      expect(http.expectOne(OVERVIEW).request.context.get(FILLS_PAGE)).toBeFalse();
    });

    it('another error: can be tried again', async () => {
      await open(null);
      http.expectOne(OVERVIEW).error(new ProgressEvent('error'));
      expect(text('[role=alert]')).toBe("Couldn't load this group.");
      press('Try again');
      await reloaded();
      expect(text('h1')).toBe('Trip');
      expect(text('[role=alert]')).toBeUndefined();
    });

    it('an error after a change keeps the page', async () => {
      await open();
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await soon();
      http.expectOne(OVERVIEW).error(new ProgressEvent('error'));
      expect(text('h1')).toBe('Trip');
      expect(text('[role=alert]')).toBe("Couldn't update this group. The numbers here may be old.");
    });

    it('drops an answer from before the last change', async () => {
      await open();
      const { paymentChanged } = TestBed.inject(SplitzService);
      paymentChanged.next(1);
      await soon();
      const before = http.expectOne(OVERVIEW);
      paymentChanged.next(1);
      await soon();
      expect(before.cancelled).toBeTrue();
      http.expectOne(OVERVIEW).flush(group({ name: 'New name' }));
      expect(text('h1')).toBe('New name');
    });

    it('drops an answer that comes after leaving, also a refusal', async () => {
      await open(null);
      const request = http.expectOne(OVERVIEW);
      await harness.navigateByUrl('/recent-activity');
      expect(request.cancelled).toBeTrue();
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await soon();
      expect(show).not.toHaveBeenCalled();
    });

    it('never mixes two groups', async () => {
      await open(null, '/group/7/2');
      const other = http.expectOne(overviewOf(2));
      await open(null);
      expect(other.cancelled).toBeTrue();
      expect(text('h1')).withContext('nothing of the other one').toBeUndefined();
      http.expectOne(OVERVIEW).flush(group());
      expect(text('h1')).toBe('Trip');
      await harness.navigateByUrl('/group/7/2');
      expect(text('h1')).toBeUndefined();
      http.expectOne(overviewOf(2)).flush(group({ groupId: 2, name: 'Flat' }));
      expect(text('h1')).toBe('Flat');
    });
  });

  describe('tabs on a phone', () => {
    const url = () => TestBed.inject(Router).url;
    const visible = () => [...page().querySelectorAll('section')].filter(s => !s.classList.contains('max-lg:hidden')).map(s => s.getAttribute('aria-labelledby'));
    const tab = async (label: string) => { press(label); await until(() => (refresh(), buttons(label)[0].ariaPressed === 'true')); };

    it('are in the address, without a step in the history', async () => {
      await open();
      expect(visible()).toEqual(['expenses-title']);
      const steps = history.length;
      await tab('Spending');
      expect([url(), visible()]).toEqual(['/group/7/1?tab=spending', ['spending-title']]);
      await tab('Expenses');
      expect([url(), visible()]).toEqual(['/group/7/1', ['expenses-title']]);
      expect(history.length).toBe(steps);
    });

    it('open from the address, and stay open when the group is loaded again', async () => {
      await open(group(), '/group/7/1?tab=balances');
      expect(visible()).toEqual(['balances-title']);
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await reloaded();
      expect(visible()).toEqual(['balances-title']);
    });

    it('unknown: expenses', async () => {
      await open(group(), '/group/7/1?tab=chart');
      expect(visible()).toEqual(['expenses-title']);
    });
  });

  // The bottom bar is not on this page: the arrow must always lead somewhere in the app
  for (const [name, from, extras, expected] of [
    ['a link', '/recent-activity', {}, '/recent-activity'],
    ['an address that replaced the one before', '/recent-activity', { replaceUrl: true }, '/all-groups'],
    ['the first page', null, {}, '/all-groups']
  ] as const) {
    it(`goes back to ${expected} when the group was opened by ${name}, also after changing the tab`, async () => {
      const router = TestBed.inject(Router);
      if (from) await router.navigateByUrl(from);
      await router.navigateByUrl('/group/7/1', extras);
      router.initialNavigation(); // listens to Back
      http.match(OVERVIEW).filter(r => !r.cancelled).forEach(r => r.flush(group()));
      refresh();
      press('Balances');
      await until(() => router.url === '/group/7/1?tab=balances');
      http.match(OVERVIEW);
      press('Back');
      await until(() => router.url === expected);
      http.match(OVERVIEW);
    });
  }

  describe('search', () => {
    const box = () => page().querySelector('input[type=search]') as HTMLInputElement;
    const search = (words: string) => { box().value = words; box().dispatchEvent(new Event('input')); refresh(); };
    const names = () => [...page().querySelectorAll('li[data-row] .font-semibold.wrap-anywhere')].map(name => name.textContent);
    const announced = () => text('#expenses-title ~ [role=status]');
    const payment = { settlementId: 1, paidByUserId: 8, paidByName: 'Bob', paidToUserId: 7, paidToName: 'Me', amount: 40, createdAt: '2025-06-01T09:00:00' };
    const trip = () => group({
      expenses: [expense(1, { name: 'Dinner at the shack', amount: 12400 }), expense(2, { name: 'Fuel', paidBy: 'Kabir' })], settlements: [payment]
    });

    for (const [words, found] of [
      ['DINNER', ['Dinner at the shack']], [' fuel ', ['Fuel']], ['kabir', ['Fuel']], ['12400', ['Dinner at the shack']], ['12,400', ['Dinner at the shack']],
      ['₹40', ['Bob paid you']], ['bob ₹40', ['Bob paid you']], ['₹12,400', ['Dinner at the shack']], ['(', []], ['.*', []],
      ['bob 12400', ['Dinner at the shack']], ['shack dinner', ['Dinner at the shack']], ['kabir dinner', []],
      ['bob', ['Dinner at the shack', 'Bob paid you']], ['  ', ['Dinner at the shack', 'Fuel', 'Bob paid you']]
    ] as const) {
      it(`"${words}" finds ${found.length}`, async () => {
        await open(trip());
        search(words);
        expect(names()).toEqual([...found]);
        const result = !words.trim() ? '' : !found.length ? 'Nothing matches' : found.length === 1 ? '1 result' : `${found.length} results`;
        expect(text('#expenses-title ~ p[aria-hidden]') ?? '').toBe(found.length ? result : '');
        await until(() => announced() === result);
        expect(text('dl')).withContext('the spending stays that of the group').toContain('₹12,500.00');
      });
    }

    it('without a result: says so, and clearing shows all of them again', async () => {
      await open(trip());
      search('hotel');
      expect(names()).toEqual([]);
      expect(text('h3')).toBe('Nothing matches');
      expect(buttons('Clear search').length).toBe(1);
      press('Clear search');
      expect(names().length).toBe(3);
      expect(box().value).toBe('');
      expect(document.activeElement).toBe(box());
    });

    it('finds an old expense that is not in the page yet', async () => {
      await open(group({ expenses: Array.from({ length: 100 }, (_, i) => expense(i + 1)) }));
      search('expense 98');
      expect(names()).toEqual(['Expense 98']);
      expect(buttons('Show earlier expenses')).toEqual([]);
      search('');
      expect(names().length).toBeLessThanOrEqual(30);
    });

    it('can be cleared with a button in the box, in every browser', async () => {
      await open(trip());
      const room = () => getComputedStyle(box()).paddingRight;
      expect(buttons('Clear search')).toEqual([]);
      expect(room()).withContext('for the hint').toBe('16px');
      search('fuel');
      expect(room()).withContext('for the button').toBe('48px');
      press('Clear search');
      expect(names().length).toBe(3);
      expect(document.activeElement).toBe(box());
    });

    it('tells screen readers the result once, after the typing', async () => {
      await open(trip());
      const heard = new Set<string | undefined>();
      for (const words of ['d', 'di', 'zz', 'fuel']) { search(words); heard.add(announced()); }
      await until(() => (heard.add(announced()), announced() !== ''));
      expect([...heard]).toEqual(['', '1 result']);
    });

    it('does not work out the names of the days again for every key', async () => {
      await open(trip());
      const format = spyOn(Intl.DateTimeFormat.prototype, 'formatToParts').and.callThrough();
      search('d');
      search('dinner');
      expect(format).not.toHaveBeenCalled();
    });

    it('draws a few rows at a time after it is cleared', async () => {
      const all = () => page().querySelectorAll('li[data-row]').length;
      const drawn = (count: number) => until(() => (refresh(), all() === count));
      await open(group({ expenses: Array.from({ length: 100 }, (_, i) => expense(i + 1)) }));
      search('expense 98'); // while the first ones are still being drawn
      await soon();
      search('');
      expect(all()).toBeLessThan(30);
      await drawn(30);
      press('Show earlier expenses');
      await drawn(60);
      search('expense 98');
      search('');
      expect(all()).toBe(30);
      press('Show earlier expenses');
      expect(all()).withContext('not 60 at once').toBe(36);
      await drawn(60);
    });

    it('stays when the group is loaded again', async () => {
      await open(trip());
      search('fuel');
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await reloaded(trip());
      expect(names()).toEqual(['Fuel']);
    });
  });

  describe('adding an expense', () => {
    const SAVE = api(environment.endpoints.EXPENSE);
    const form = () => dialog(ExpenseModalComponent);
    const saveButton = () => page().querySelector('app-expense-modal button[form]') as HTMLButtonElement;
    const submit = () => { saveButton().click(); refresh(); };

    beforeEach(async () => {
      TestBed.inject(DashboardStore).load();
      http.expectOne(api(environment.endpoints.DASHBOARD)).flush({});
      await open();
      press('Add expense');
      await opened(ExpenseModalComponent);
      Object.assign(form(), { description: 'Dinner', amount: 100, paidBy: 7 });
      form().splitMembers.forEach(m => (m.isSelected = true));
      refresh();
    });

    it('sends it once, closes, and loads the group and the sidebar once', async () => {
      (harness.routeDebugElement!.componentInstance as GroupsComponent).search('fuel');
      submit();
      expect(saveButton().disabled).toBeTrue();
      submit();
      http.expectOne(SAVE).flush({});
      refresh();
      expect(form()).toBeUndefined();
      expect((page().querySelector('input[type=search]') as HTMLInputElement).value).toBe('');
      expect(show.calls.allArgs()).toEqual([['Expense added', 'success']]);
      http.expectOne(api(environment.endpoints.DASHBOARD)).flush({});
      await reloaded(group({ expenses: [expense(1), expense(2)], debts: [debt(7, 8, 150)] }));
      expect(text('ul')).toContain('Expense 1');
      expect(text()).toContain('Expense 2');
      expect(text('app-group-balances')).toContain('₹150.00');
      expect(text('app-group-spending')).toContain('₹200.00');
    });

    it('offline: shows the error, keeps what was typed and can try again', async () => {
      submit();
      http.expectOne(SAVE).error(new ProgressEvent('error'));
      refresh();
      const error = () => page().querySelector('app-expense-modal [role=alert]')?.textContent;
      expect(error()).toBe('Could not add the expense. Please try again.');
      expect(show).not.toHaveBeenCalled();
      expect([form().description, form().amount, saveButton().disabled]).toEqual(['Dinner', 100, false]);
      submit();
      expect(error()).withContext('while trying again').toBeUndefined();
      http.expectOne(SAVE).error(new ProgressEvent('error'));
      form().close.emit();
      refresh();
      press('Add expense');
      await opened(ExpenseModalComponent);
      expect(error()).withContext('in a new form').toBeUndefined();
    });

    it('cannot be closed while saving, so the answer never reaches another form', async () => {
      const close = async () => {
        const backdrop = page().querySelector('app-expense-modal dialog') as HTMLDialogElement;
        [backdrop.querySelector('button')!, backdrop].forEach(e => e.click());
        await soon(); // the browser reports the closing a moment later
        refresh();
      };
      submit();
      await close();
      expect(form()?.description).toBe('Dinner');
      http.expectOne(SAVE).error(new ProgressEvent('error'));
      refresh();
      await close();
      expect(form()).toBeUndefined();
    });
  });

  describe('an expense', () => {
    const DETAILS = api(`${environment.endpoints.GET_EXPENSE_DETAILS}/2`);
    const three = () => group({ expenses: [expense(1), expense(2, { payerCount: 3 }), expense(3)] });
    const details = { expenseId: 2, name: 'Dinner', amount: 100, category: 1, paidBy: { userId: 8, userName: 'Bob' }, splits: [{ userId: 7, userName: 'Me', amount: 50 }, { userId: 8, userName: 'Bob', amount: 50 }] };
    const show2 = async (answer = three()) => {
      await open(answer);
      page().querySelector<HTMLElement>('[data-expense="2"]')!.click();
      await opened(ExpenseDetailsComponent);
      http.expectOne(DETAILS).flush({ data: details });
      refresh();
    };
    const focused = async () => { await soon(); refresh(); return (document.activeElement as HTMLElement).dataset['expense'] ?? document.activeElement!.tagName; };

    it('opens its details, and closing gives the focus back to its row', async () => {
      await show2();
      expect(text('app-expense-details h3')).toBe('Dinner');
      press('Close');
      expect(await focused()).toBe('2');
      expect(dialog(ExpenseDetailsComponent)).toBeUndefined();
    });

    it('says how many paid', async () => {
      await open(three());
      expect(text('[data-expense="2"]')).toContain('Bob +2 paid ₹100.00');
    });

    it("the group's name in the details only closes them", async () => {
      await show2();
      const { url } = TestBed.inject(Router);
      press('Trip');
      expect(await focused()).toBe('2');
      expect(TestBed.inject(Router).url).toBe(url);
    });

    it('edit: opens without another request for the group, and one reload follows', async () => {
      await show2();
      press('Edit expense');
      await opened(ExpenseModalComponent);
      expect(dialog(ExpenseModalComponent).members!.length).toBe(2);
      http.expectOne(DETAILS).flush({ data: details });
      dialog(ExpenseModalComponent).edit.emit({ expenseId: 2 });
      http.expectOne(api(environment.endpoints.UPDATE_EXPENSE)).flush({});
      http.expectOne(DETAILS).flush({ data: { ...details, amount: 700 } });
      await reloaded(group({ expenses: [expense(1), expense(2, { amount: 700 }), expense(3)], debts: [debt(7, 8, 400)] }));
      expect(text('app-expense-details')).toContain('₹700.00');
      expect(text('[data-expense="2"]')).toContain('₹700.00');
      expect(text('app-group-balances')).toContain('₹400.00');
      expect(text('app-group-spending')).toContain('₹900.00');
    });

    for (const [name, before, after, next] of [
      ['the next row', [1, 2, 3], [1, 3], '3'], ['the one above when it was the last', [1, 2], [1], '1'], ['the heading when it was the only one', [2], [], 'H1']
    ] as const) {
      it(`delete: one reload follows, and the focus is on ${name}`, async () => {
        await show2(group({ expenses: before.map(id => expense(id)) }));
        press('Delete');
        press('Delete expense');
        http.expectOne(api(`${environment.endpoints.DELETE_EXPENSE}/2`)).flush({});
        refresh();
        expect(dialog(ExpenseDetailsComponent)).toBeUndefined();
        await reloaded(group({ expenses: after.map(id => expense(id)), debts: [], userSummaries: [] }));
        expect(page().querySelector('[data-expense="2"]')).toBeNull();
        expect(await focused()).toBe(next);
        if (after.length) expect(text('app-group-spending')).toContain(`Spent since the start₹${after.length}00.00`);
      });
    }

    it('a payment opens too, and undoing it reloads the group once and goes to the next row', async () => {
      const payment = { settlementId: 4, paidByUserId: 8, paidByName: 'Bob', paidToUserId: 7, paidToName: 'Me', amount: 5, createdAt: '2099-01-01T00:00:00', recordedByUserId: 7, recordedByName: 'Me' };
      await open(group({ expenses: [expense(1)], settlements: [payment] }));
      page().querySelector<HTMLElement>('[data-payment="4"]')!.click();
      await opened(PaymentDetailsComponent);
      expect(text('app-payment-details dl')).toMatch(/Group\s*Trip.*Recorded by\s*You/);
      press('Close');
      expect((await focused(), document.activeElement as HTMLElement).dataset['payment']).toBe('4');

      page().querySelector<HTMLElement>('[data-payment="4"]')!.click();
      await opened(PaymentDetailsComponent);
      press('Undo');
      press('Undo payment');
      http.expectOne(request => request.method === 'DELETE' && request.url.endsWith('/api/Settleup/4')).flush({});
      refresh();
      expect(dialog(PaymentDetailsComponent)).toBeUndefined();
      await reloaded(group({ expenses: [expense(1)] }));
      expect(await focused()).toBe('1');
    });
  });

  describe('settling up', () => {
    const SETTLE = api(environment.endpoints.SETTLEUP);
    const title = () => text('app-settleup');

    for (const [name, debts, button, expected] of [
      ['what you owe', [debt(9, 7, 6), debt(7, 8, 4)], 'Settle up', 'You pay P8, in Trip'],
      ['what you are owed', [debt(9, 10, 5), debt(9, 7, 6)], 'Got paid', 'P9 paid you, in Trip'],
      ['a debt between others', [debt(9, 10, 5)], 'Record payment', 'P9 paid P10, in Trip'],
      ['the people selects with an older API', undefined, 'Settle up', 'You pay Bob <b>, in Trip']
    ] as const) {
      it(`opens with ${name}`, async () => {
        await open(group({ debts: debts && [...debts] }));
        press(button);
        await opened(SettleupComponent);
        expect(title()).toContain(expected);
        expect(page().querySelectorAll('app-settleup select').length).toBe(debts ? 0 : 2);
      });
    }

    it('from the bar at the bottom: opens the only debt, or the balances to choose one', async () => {
      const bar = () => buttons('Settle up').find(b => b.closest('.fixed'));
      await open();
      bar()!.click();
      await opened(SettleupComponent);
      dialog(SettleupComponent).close.emit();
      TestBed.inject(SplitzService).paymentChanged.next(1);
      await reloaded(group({ debts: [debt(7, 8, 60), debt(7, 9, 40)] }));
      bar()!.click();
      await until(() => (refresh(), !bar()));
      expect(dialog(SettleupComponent)).toBeUndefined();
      expect(TestBed.inject(Router).url).toBe('/group/7/1?tab=balances');
    });

    it('records a payment once, also when the answer is lost and it is saved again', async () => {
      await open();
      press('Settle up');
      await opened(SettleupComponent);
      expectSavedOnce(harness.fixture, http, 'app-settleup', SETTLE, 'Record payment', () => {
        const field = page().querySelector('#settle-amount') as HTMLInputElement;
        field.value = '60';
        field.dispatchEvent(new Event('input'));
      });
      await soon();
    });

    it('loads the group once after the payment, and once after Undo', async () => {
      await open();
      press('Settle up');
      await opened(SettleupComponent);
      press('Record payment');
      const request = http.expectOne(SETTLE);
      expect(request.request.body).toEqual({ groupId: 1, paidByUserId: 7, paidToUserId: 8, amount: 100 });
      request.flush({ success: true, settlementId: 55 });
      refresh();
      expect(dialog(SettleupComponent)).toBeUndefined();
      await reloaded(group({ debts: [], userSummaries: [] }));
      expect(text()).toContain('Nobody owes anything in this group.');

      show.calls.mostRecent().args[3].run();
      http.expectOne(api('/api/Settleup/55')).flush({ success: true });
      await reloaded();
      expect(text()).toContain('You pay P8');
    });

    it('does not load for a payment in another group', async () => {
      await open();
      TestBed.inject(SplitzService).paymentChanged.next(2);
      await soon();
    });
  });

  describe('the members dialog', () => {
    beforeEach(async () => {
      await open();
      press('Group details');
      await opened(MembersDialogComponent);
      http.match(r => r.url.includes('invite-link'));
    });

    it('gets the whole overview', () => {
      expect(dialog(MembersDialogComponent).overview.expenses!.length).toBe(1);
      expect(dialog(MembersDialogComponent).currentUserId).toBe(7);
    });

    it('stays open while the group is loaded once after adding someone', async () => {
      TestBed.inject(SplitzService).onAddMemeber({ groupId: 1, userEmails: ['c@x.in'] }).subscribe(() => dialog(MembersDialogComponent).changed.emit());
      http.expectOne(r => r.url.includes(environment.endpoints.ADDUSERTOGROUP)).flush({});
      await reloaded(group({ membersCount: 3, members: [...group().members, { memberId: 9, memberName: 'Cara', memberEmail: '' }] }));
      expect(text('app-members-dialog')).toContain('Cara');
      expect(text('h1 + p')).toBe('3 members');
    });

    it('does not ask for a group that was just left, while the next page is loaded', async () => {
      TestBed.inject(SplitzService).leaveGroup(1).subscribe();
      http.expectOne(api('/api/Group/1/leave')).flush({});
      await soon();
      http.expectNone(OVERVIEW);
    });

    it('"See balances" closes it and opens the balances', async () => {
      const { showBalances, close } = dialog(MembersDialogComponent);
      showBalances.emit();
      close.emit();
      refresh();
      expect(dialog(MembersDialogComponent)).toBeUndefined();
      await until(() => TestBed.inject(Router).url === '/group/7/1?tab=balances');
    });
  });

  for (const width of [320, 360, 412, 1023, 1024, 1299, 1300, 1920]) {
    it(`fits ${width}px, with long names and large amounts`, async () => {
      const long = 'Venkatanarasimharajuvaripeta'.repeat(2);
      await open(group({
        name: long, debts: [{ ...debt(7, 8, 999999999.99), toName: long }], userSummaries: [{ userId: 7, name: 'Me', balance: -999999999.99 }],
        expenses: Array.from({ length: 12 }, (_, i) => expense(i + 1, { name: long, paidBy: long, amount: 999999999.99, yourShare: 999999999.99 }))
      }));
      const copy = renderAtWidth(page(), width);
      try {
        const box = (selector: string) => copy.querySelector(selector)!.getBoundingClientRect();
        expect(copy.documentElement.scrollWidth).withContext('no sideways scrolling').toBeLessThanOrEqual(width);
        const [title, details] = [box('h1'), box('[aria-label="Group details"]')];
        expect(title.width).withContext('room for the name').toBeGreaterThanOrEqual(width / 2);
        expect(details.left).toBeGreaterThanOrEqual(title.right);
        expect(Math.min(details.width, details.height)).toBeGreaterThanOrEqual(44);
        const [expenses, balances, spending] = ['expenses', 'balances', 'spending'].map(id => box(`[aria-labelledby=${id}-title]`));
        if (width < 1024) expect([balances.width, spending.width]).toEqual([0, 0]);
        else {
          expect(balances.left).toBeGreaterThan(expenses.right);
          expect(balances.top).toBe(expenses.top);
          if (width < 1300) expect(spending.top).withContext('below').toBeGreaterThanOrEqual(balances.bottom);
          else expect(spending.left).withContext('next to it').toBeGreaterThan(balances.right);
        }
        for (const line of copy.querySelectorAll('.\\@container p')) expect(line.scrollWidth).withContext('balance').toBeLessThanOrEqual(line.clientWidth);
        copy.querySelector('[aria-labelledby=spending-title]')!.classList.remove('max-lg:hidden'); // another tab on a phone
        expect(box('[aria-labelledby=spending-title] .font-bold.tabular-nums').height).withContext('what was spent, on one line').toBeLessThan(60);
        const category = copy.querySelector('app-group-spending li .truncate')!;
        expect(category.scrollWidth).withContext('the name of a category').toBeLessThanOrEqual(category.clientWidth);
      } finally {
        copy.defaultView!.frameElement!.remove();
      }
    });
  }

  it('shows every amount in the currency of the group, and passes it to the forms', async () => {
    await open(group({ currency: 'USD', settlements: [{ settlementId: 5, paidByUserId: 7, paidByName: 'Me', paidToUserId: 8, paidToName: 'Bob', amount: 3, createdAt: '2026-01-02T09:00:00' }] }));
    expect(text()).toContain('You owe$100.00');
    expect(text()).not.toContain('₹');
    press('Settle up');
    expect((await opened(SettleupComponent)).debt!.currency).toBe('USD');
    dialog(SettleupComponent).close.emit();
    press('Add expense');
    expect((await opened(ExpenseModalComponent)).currency).toBe('USD');
  });

  it('shows the new currency in the open form when the API refuses the old one', async () => {
    await open(group({ currency: 'USD' }));
    press('Add expense');
    const form = await opened(ExpenseModalComponent);
    form.save.emit({ name: 'Tea' });
    const message = 'The currency of this group has changed. Check the amount and try again.';
    http.expectOne(api(environment.endpoints.EXPENSE)).flush({ code: 'CURRENCY_CHANGED', message }, { status: 409, statusText: 'Conflict' });
    await reloaded(group({ currency: 'EUR' }));
    expect([form.currency, form.error]).toEqual(['EUR', message]);
  });
});
